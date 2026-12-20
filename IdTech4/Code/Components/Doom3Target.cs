namespace IdTech4;

/// <summary>
/// The <c>target_*</c> entities (idTarget and its subclasses) that do something to what they target when they're
/// activated, by <see cref="ClassName"/>, from base gamex86.dll (each class's event table answers only
/// <c>activate</c>):
/// <list type="bullet">
/// <item><c>idTarget</c> (target_null): nothing (no events of its own).</item>
/// <item><c>idTarget_Remove</c> (0x10097150): every target, then itself, is removed (posted for 0 ms).</item>
/// <item><c>idTarget_Show</c> (0x10097270): every target is shown (its class's Show), then it removes itself.</item>
/// <item><c>idTarget_LockDoor</c> (0x10099c30): every door it targets is unlocked if it's locked, else locked with this
/// one's <c>locked</c> key (default 1), as the door's <c>lock</c> event does. It stays.</item>
/// <item><c>idTarget_SetKeyVal</c> (0x1009c2c0): for every target, each of its own keys that starts with <c>keyval</c>
/// holds "key;value" (split at the first ';', which must not be first), and the target gets that key; for a key that
/// starts with <c>gui_</c> its GUIs' state gets it too. Then the game reads some keys again (UpdateChangeableSpawnArgs):
/// a light its colour and parms (see <see cref="Doom3Light.KeysChanged"/>); idEntity's own (0x1001d510) reads only
/// <c>cameraTarget</c> and GUI keys, not colour or parms.</item>
/// <item><c>idTarget_SetShaderParm</c>, <c>_SetShaderTime</c>, <c>_FadeEntity</c>, <c>_LightFadeIn</c>,
/// <c>_LightFadeOut</c>: see each one's method.</item>
/// <item><c>idTarget_CallObjectFunction</c> (0x10099d90): every target with a script object runs that object's
/// function named by the <c>call</c> key on itself, at once (idThread::Start). Targets without an object are skipped.</item>
/// <item><c>idTarget_EndLevel</c> and <c>idTarget_LevelTrigger</c>: see <see cref="Doom3LevelChange"/>.</item>
/// <item>The player's (<c>idTarget_EnableLevelWeapons</c>, <c>_RemoveWeapons</c>, <c>_Tip</c>, <c>_GiveEmail</c>,
/// <c>_GiveSecurity</c>, <c>_SetPrimaryObjective</c>, <c>_EnableStamina</c>, <c>idObjective</c>,
/// <c>idObjectiveComplete</c>): nothing, as the host game's player has none of that.</item>
/// </list>
/// They run on the host; what they change reaches clients through <see cref="Doom3EntitySync"/>.
/// </summary>
[Title( "Doom 3 Target" ), Category( "Doom 3" ), Icon( "my_location" )]
public sealed class Doom3Target : Component, IDoom3Activatable
{
	/// <summary>The game's class for it (its spawnclass).</summary>
	[Property] public string ClassName { get; set; }

	Doom3Entity Entity => Components.Get<Doom3Entity>();

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || Entity is not { } entity )
			return;
		var scripts = Doom3ScriptSystem.Get( Scene );
		switch ( ClassName )
		{
			case "idTarget_Remove":
				// Its targets as they are now, not when the event runs.
				scripts?.Post( entity, 0, Doom3PostedEvents.ImmediateRemove, entity.TargetEntities().ToArray() );
				break;
			case "idTarget_Show":
				foreach ( var target in entity.TargetEntities().ToArray() )
					Doom3EntitySync.Hide( target, false );
				scripts?.Post( entity, 0, Doom3PostedEvents.ImmediateRemove );
				break;
			case "idTarget_LockDoor":
			{
				int locked = (int)Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "locked" ) ?? "1", true );
				foreach ( var target in entity.TargetEntities().ToArray() )
					if ( target.Components.Get<Doom3Door>() is { } door )
						door.Lock( door.IsLocked ? 0 : locked );
				break;
			}
			case "idTarget_SetKeyVal":
				SetKeyVal( entity );
				break;
			case "idTarget_CallObjectFunction":
				CallObjectFunction( entity, scripts );
				break;
			case "idTarget_EndLevel":
				Doom3LevelChange.Get( Scene )?.EndLevel( entity );
				break;
			case "idTarget_LevelTrigger":
				Doom3LevelChange.Get( Scene )?.AddLevelTrigger( entity );
				break;
			case "idTarget_SetShaderParm":
				SetShaderParm( entity );
				break;
			case "idTarget_SetShaderTime":
			{
				// 0x10097a70: parm 4 of every target becomes minus the game time in seconds, and a light's own parm 4 too.
				float offset = -(scripts?.EventTime ?? 0) * 0.001f;
				foreach ( var target in entity.TargetEntities().ToArray() )
				{
					Doom3ShaderParms.For( target )?.SetParm( 4, offset );
					Doom3Light.Of( target )?.SetParm( 4, offset );
				}
				break;
			}
			case "idTarget_FadeEntity":
				FadeEntity( entity, scripts );
				break;
			case "idTarget_LightFadeIn" or "idTarget_LightFadeOut":
			{
				// 0x10097db0 / 0x10097f40: every light it targets fades in or out over its "fadetime" (0); others are warned of.
				float seconds = Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "fadetime" ) ?? "0", false );
				foreach ( var target in entity.TargetEntities().ToArray() )
				{
					if ( Doom3Light.Of( target ) is not { } light )
					{
						Log.Warning( $"'{entity.EntityName}' targets non-light '{target.EntityName}'" );
						continue;
					}
					if ( ClassName == "idTarget_LightFadeIn" )
						light.FadeIn( seconds );
					else
						light.FadeOut( seconds );
				}
				break;
			}
		}
	}

	/// <summary>
	/// idTarget_SetShaderParm (0x10097810): with a <c>_color</c> key, every target gets that colour (the class's SetColor,
	/// so a light's base colour); then for each of its <c>shaderParm0</c> to <c>11</c> keys, every target gets that parm (the
	/// entity's, which for a light is its model's). With <c>toggle</c>, a parm that was 0 or 1 is flipped in its own key for
	/// the next time.
	/// </summary>
	static void SetShaderParm( Doom3Entity entity )
	{
		var targets = entity.TargetEntities().ToArray();
		if ( Doom3EntityEvents.Value( entity, "_color" ) is { } text )
		{
			var color = Doom3EntityEvents.Vector( text );
			foreach ( var target in targets )
			{
				if ( Doom3Light.Of( target ) is { } light )
					light.SetColor( color );
				else
					Doom3ShaderParms.For( target )?.SetColor( color );
			}
		}
		bool toggle = Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "toggle" ), true ) != 0;
		for ( int i = 0; i < Formats.Expression.ParmCount; i++ )
		{
			if ( Doom3EntityEvents.Value( entity, $"shaderParm{i}" ) is not { } value )
				continue;
			float parm = Doom3EntityEvents.LeadingNumber( value, false );
			foreach ( var target in targets )
				Doom3ShaderParms.For( target )?.SetParm( i, parm );
			if ( toggle && parm is 0 or 1 )
				Doom3EntitySync.SetKey( entity, $"shaderParm{i}", ((int)parm ^ 1).ToString( "F6", System.Globalization.CultureInfo.InvariantCulture ) );
		}
	}

	/// <summary>
	/// idTarget_FadeEntity (0x10097b10, Think 0x10097c00): with targets, it fades every one of them from the colour and
	/// alpha its first target has now to its own (its <c>_color</c> and <c>shaderParm3</c>) over its <c>fadetime</c>
	/// (0), starting at the game time now. A light fades its base colour, as its SetColor does.
	/// </summary>
	static void FadeEntity( Doom3Entity entity, Doom3ScriptSystem scripts )
	{
		var targets = entity.TargetEntities().ToArray();
		if ( targets.Length == 0 )
			return;
		var first = targets[0];
		var from = Doom3Light.Of( first ) is { } firstLight ? firstLight.Color : Doom3ShaderParms.For( first )?.Color ?? Vector4.One;
		var own = Doom3ShaderParms.SpawnParms( entity );
		var to = entity.Components.Get<Doom3ShaderParms>()?.Color ?? new Vector4( own[0], own[1], own[2], own[3] );
		int start = scripts?.EventTime ?? 0;
		float seconds = Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "fadetime" ) ?? "0", false );
		int end = start + (int)MathF.Round( seconds * 1000 );
		foreach ( var target in targets )
		{
			if ( Doom3Light.Of( target ) is { } light )
				light.Fade( from, to, start, end );
			else
				Doom3ShaderParms.For( target )?.Fade( from, to, start, end );
		}
	}

	static void SetKeyVal( Doom3Entity entity )
	{
		var pairs = entity.Keys.Where( x => x.Key.StartsWith( "keyval", StringComparison.OrdinalIgnoreCase ) ).Select( x => x.Value ).ToArray();
		foreach ( var target in entity.TargetEntities().ToArray() )
		{
			foreach ( var pair in pairs )
			{
				int split = pair?.IndexOf( ';' ) ?? -1;
				if ( split <= 0 )
					continue;
				var key = pair[..split];
				var value = pair[(split + 1)..];
				Doom3EntitySync.SetKey( target, key, value );
				// A door's lock is its "locked" spawnArg (IsLocked 0x1005f000 reads it each time), which admin's
				// target_setkeyval sets.
				if ( key.Equals( "locked", StringComparison.OrdinalIgnoreCase ) && target.Components.Get<Doom3Door>() is { } door )
					door.Locked = (int)Doom3EntityEvents.LeadingNumber( value, true );
				if ( !key.StartsWith( "gui_", StringComparison.OrdinalIgnoreCase ) )
					continue;
				foreach ( var gui in target.Guis.ToArray() )
					if ( gui.IsValid() && gui.Slot is >= 1 and <= 3 )
						gui.SetState( key, value );
			}
			// 0x1009c541: then the target's UpdateChangeableSpawnArgs, which for a light reads its colour and parms again.
			if ( pairs.Length > 0 )
				Doom3Light.Of( target )?.KeysChanged();
		}
	}

	static void CallObjectFunction( Doom3Entity entity, Doom3ScriptSystem scripts )
	{
		var name = entity.Key( "call" ) ?? "";
		foreach ( var target in entity.TargetEntities().ToArray() )
		{
			var script = target.Script;
			if ( script.ObjectType is null || scripts?.RuntimeFor( target ) is not { } runtime )
				continue;
			if ( script.ObjectType.FindMethod( name ) is not { } function )
			{
				Log.Warning( $"Function '{name}' not found on entity '{target.EntityName}' for function call from '{entity.EntityName}'" );
				continue;
			}
			runtime.Call( function, script, default, scripts.WorldOf( target.GameObject ) );
		}
	}
}

/// <summary>
/// <c>func_activator</c> (idActivator, base gamex86.dll): a box 8 units across (Spawn 0x10051050) that, while it's on,
/// touches every trigger it's in each frame as something other than a player (Think 0x1004fd90), so only triggers that
/// anything may touch (<c>anyTouch</c>, <c>noClient</c>) go off. Once it has touched a trigger it turns off, unless
/// <c>stay_on</c>. It starts on unless <c>start_off</c>; activating it turns it on or off (0x1009ce00). It's usually bound
/// to a mover, which carries it into triggers. Runs on the host.
/// </summary>
[Title( "Doom 3 Activator" ), Category( "Doom 3" ), Icon( "ads_click" )]
public sealed class Doom3Activator : Component, IDoom3Activatable, IDoom3Saved
{
	[Property] public bool On { get; set; } = true;
	[Property] public bool StayOn { get; set; }

	string IDoom3Saved.StateName => "activator";

	void IDoom3Saved.KeepState( Doom3StateFields state ) => On = state.Value( "on", On );

	const float HalfSize = 4;

	readonly List<Doom3Trigger> triggersNow = [];

	public void Activate( GameObject activator ) => On = !On;

	protected override void OnFixedUpdate()
	{
		if ( !On || !Doom3EntitySync.IsAuthority || Doom3ScriptSystem.Get( Scene ) is { IsHeld: true } )
			return;
		var box = new BBox( WorldPosition - new Vector3( HalfSize ), WorldPosition + new Vector3( HalfSize ) );
		bool touched = false;
		// From a copy (a touch can add or remove triggers), kept on it rather than made each tick.
		triggersNow.Clear();
		triggersNow.AddRange( Scene.GetAllComponents<Doom3Trigger>() );
		foreach ( var trigger in triggersNow )
		{
			// Only those it could set off: others may touch them, or they look for a name.
			if ( !trigger.IsValid() || !trigger.Touchable || !trigger.TouchOther && trigger.EntityNameFilter is null )
				continue;
			if ( trigger.Components.Get<BoxCollider>() is not { IsTrigger: true } collider )
				continue;
			var bounds = new BBox( collider.Center - collider.Scale * 0.5f, collider.Center + collider.Scale * 0.5f ).Transform( trigger.WorldTransform );
			if ( !bounds.Overlaps( box ) )
				continue;
			touched = true;
			trigger.Touch( GameObject, false );
		}
		triggersNow.Clear();
		if ( touched && !StayOn )
			On = false;
	}
}
