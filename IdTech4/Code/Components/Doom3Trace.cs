using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// <c>sys.trace</c> and <c>sys.tracePoint</c>, and the <c>getTrace*</c> events that read the last one's result, from
/// idThread's event table (base gamex86.dll 0x101e8a48) on the engine's physics.
/// <para>
/// The game: trace (0x10142060) sweeps a box from <c>mins</c> to <c>maxs</c>, turned by nothing, or a point when both are
/// the origin; tracePoint (0x101421a0) a point. Both go through gameLocal.clip with the contents mask, skipping
/// <c>passEntity</c>, store the result in one trace shared by every thread (0x10519350) and give its fraction.
/// getTraceFraction (0x101421e0) and getTraceEndPos (0x10142200) give the stored fraction and end point;
/// getTraceNormal (0x10142230) and getTraceEntity (0x10141310) the hit's normal and entity, but only when the fraction is
/// below 1 ('0 0 0' and null otherwise); getTraceJoint (0x10142290) and getTraceBody (0x10142330) the joint and body of an
/// animated entity that was hit there, otherwise "".
/// </para>
/// <para>
/// How the game's contents masks (doom_defs.script's <c>CONTENTS_*</c>) map onto the mount, whose colliders carry no
/// contents: <c>SOLID</c> hits every collider that isn't a trigger and isn't a player's; <c>BODY</c> hits players;
/// <c>TRIGGER</c> and <c>FLASHLIGHT_TRIGGER</c> hit triggers. The rest hit nothing the mount has: <c>RENDERMODEL</c> alone
/// went through the probe's crate in dhewm3, and the clip contents (<c>PLAYERCLIP</c>, <c>MONSTERCLIP</c>...) only ever come
/// with <c>SOLID</c> in the scripts' masks. The world's player clip brushes are in its one collision model, so a solid mask
/// hits them too, which the game's <c>MASK_SOLID</c> wouldn't. The pass entity's own colliders are skipped, not those of
/// what's bound to it. A hit's entity is the map entity that the collider belongs to (the worldspawn for the world); a
/// player gives that player's script entity (<c>$player1</c> and on), as the game gives the player. Joints and bodies are never
/// reported: the mount's animated entities have no colliders. A null pass entity is taken as none (the game ends the thread:
/// "Entity not found for event 'tracePoint'").
/// </para>
/// </summary>
static class Doom3Trace
{
	const int ContentsSolid = 1, ContentsPlayerClip = 8, ContentsMonsterClip = 16, ContentsMoveableClip = 32, ContentsIkClip = 64,
		ContentsBody = 256, ContentsRenderModel = 2048, ContentsTrigger = 4096, ContentsFlashlightTrigger = 32768;

	const int SolidContents = ContentsSolid;

	/// <summary>
	/// How far short of what it hit a trace stops, along its way: 0.25 units in each of the trace probe's hits in dhewm3 (a
	/// floor below a point and below two boxes, a player beside a point; the game's CLIP_EPSILON, assumed). Fitted to those
	/// four, which all met their surface square on.
	/// </summary>
	const float StopShort = 0.25f;

	/// <summary>The last trace's result, shared by every thread in a scene as the game's one static trace is.</summary>
	sealed class Result
	{
		public float Fraction = 1;
		public Vector3 EndPosition;
		public Vector3 Normal;
		public ScriptEntity Entity;
	}

	public static void AddNatives( ScriptRuntime runtime, Doom3ScriptSystem system )
	{
		var last = new Result();
		runtime.SetSystemNative( "trace", ( ref ScriptCall c ) =>
		{
			var mins = c.Vector( 2 );
			var maxs = c.Vector( 3 );
			Run( system.Scene, last, c.Vector( 0 ), c.Vector( 1 ), mins == Vector3.Zero && maxs == Vector3.Zero ? null : new BBox( mins, maxs ), (int)c.Float( 4 ), c.Entity( 5 ) );
			c.Return( last.Fraction );
		} );
		runtime.SetSystemNative( "tracePoint", ( ref ScriptCall c ) =>
		{
			Run( system.Scene, last, c.Vector( 0 ), c.Vector( 1 ), null, (int)c.Float( 2 ), c.Entity( 3 ) );
			c.Return( last.Fraction );
		} );
		runtime.SetSystemNative( "getTraceFraction", ( ref ScriptCall c ) => c.Return( last.Fraction ) );
		runtime.SetSystemNative( "getTraceEndPos", ( ref ScriptCall c ) => c.Return( last.EndPosition ) );
		runtime.SetSystemNative( "getTraceNormal", ( ref ScriptCall c ) => c.Return( last.Fraction < 1 ? last.Normal : Vector3.Zero ) );
		runtime.SetSystemNative( "getTraceEntity", ( ref ScriptCall c ) => c.Return( last.Fraction < 1 && last.Entity is { IsRemoved: false } hit ? hit : null ) );
		runtime.SetSystemNative( "getTraceJoint", ( ref ScriptCall c ) => c.Return( "" ) );
		runtime.SetSystemNative( "getTraceBody", ( ref ScriptCall c ) => c.Return( "" ) );
	}

	static void Run( Scene scene, Result result, Vector3 start, Vector3 end, BBox? box, int contents, ScriptEntity pass )
	{
		result.Fraction = 1;
		result.EndPosition = end;
		result.Normal = Vector3.Zero;
		result.Entity = null;
		if ( scene is null || start == end )
			return;
		bool solid = (contents & SolidContents) != 0, body = (contents & ContentsBody) != 0;
		bool triggers = (contents & (ContentsTrigger | ContentsFlashlightTrigger)) != 0;
		if ( !solid && !body && !triggers )
			return;
		// A player passed (see Doom3PlayerScript) is left out like an entity: whatever of theirs is hit.
		var passObject = (pass?.Handler as Doom3Entity)?.GameObject ?? (pass?.Handler as Doom3PlayerScript)?.Player;

		var trace = box is { } bounds ? scene.Trace.Box( bounds, start, end ) : scene.Trace.Ray( start, end );
		if ( triggers )
			trace = trace.HitTriggers();
		SceneTraceResult? best = null;
		foreach ( var hit in trace.RunAll() )
		{
			if ( !hit.Hit || hit.Collider is not { } collider || best is { } b && b.Fraction <= hit.Fraction )
				continue;
			// What a trace starts inside or overlapping it goes through: in dhewm3 points inside the floor brush (going out
			// either way, or staying in) and inside a crate model, and boxes inside or overlapping the floor (going up or
			// sideways), all gave 1 (two trace probes, nine cases).
			if ( hit.StartedSolid )
				continue;
			var owner = collider.GameObject.Components.GetInAncestorsOrSelf<Doom3Entity>();
			if ( passObject is not null && owner?.GameObject == passObject )
				continue;
			var player = collider.GameObject.Components.GetInAncestorsOrSelf<PlayerController>();
			bool isPlayer = player is not null;
			if ( isPlayer && player.GameObject == passObject )
				continue;
			if ( collider.IsTrigger ? !triggers : isPlayer ? !body : !solid )
				continue;
			best = hit;
		}
		if ( best is not { } found )
			return;
		float length = start.Distance( end );
		float fraction = Math.Clamp( (found.Fraction * length - StopShort) / length, 0, 1 );
		result.Fraction = fraction;
		result.EndPosition = start + (end - start) * fraction;
		result.Normal = found.Normal;
		result.Entity = found.Collider.GameObject.Components.GetInAncestorsOrSelf<Doom3Entity>()?.Script
			?? (Doom3Entity.PlayerOf( found.Collider ) is { } hitPlayer ? Doom3ScriptSystem.Get( scene )?.Players.EntityOf( hitPlayer.GameObject ) : null);
	}
}
