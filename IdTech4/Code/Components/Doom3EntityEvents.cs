using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// Script events that every entity answers, and the <c>sys.</c> events that need the scene. Checked in base
/// gamex86.dll against idEntity's event table (0x101e2510); the address of each handler is noted with it.
/// </summary>
static class Doom3EntityEvents
{
	public static void AddSystemNatives( ScriptRuntime runtime, Doom3ScriptSystem system )
	{
		// idThread::Event_Trigger (gamex86.dll 0x101419b0): signals SIG_TRIGGER, activates it at once with the local
		// client's player as the activator (0x10036d70), then triggers its GUIs. With several players, the host's own
		// (see Doom3ScriptSystem.LocalPlayer).
		runtime.SetSystemNative( "trigger", ( ref ScriptCall c ) =>
		{
			if ( c.Entity( 0 )?.Handler is Doom3Entity entity && entity.IsValid() )
			{
				Doom3Signal.Raise( entity, Doom3Signal.Trigger );
				entity.Activate( system.LocalPlayer );
				entity.TriggerGuis();
			}
		} );
		// 0x10141350: the global shader parms (see Doom3ScriptSystem.GlobalParms). The game has no event that reads them.
		runtime.SetSystemNative( "setShaderParm", ( ref ScriptCall c ) => system.SetGlobalParm( (int)c.Float( 0 ), c.Float( 1 ) ) );
		// Every player's screen goes to a colour, or from it back to the view. No script of the games calls fadeTo.
		runtime.SetSystemNative( "fadeOut", static ( ref ScriptCall c ) => Doom3Hud.BroadcastFade( c.Vector( 0 ), 1, c.Float( 1 ) ) );
		runtime.SetSystemNative( "fadeIn", static ( ref ScriptCall c ) => Doom3Hud.BroadcastFade( c.Vector( 0 ), 0, c.Float( 1 ) ) );

		// idThread::Event_SpawnEntity (0x101411a0): the calling thread's spawn args with "classname" set, spawned
		// (idGameLocal::SpawnEntityDef, 0x10038020), then cleared whatever happened. An unknown classname warns and gives
		// null (the probe: "Unknown classname 'x'."). See Doom3Spawner for the rest.
		runtime.SetSystemNative( "spawn", ( ref ScriptCall c ) =>
		{
			var args = c.Thread.SpawnArgs;
			args["classname"] = c.String( 0 );
			var spawner = Doom3Spawner.Get( system.Scene );
			var spawned = spawner?.SpawnProjectile( runtime, c.Thread, c.String( 0 ) ) ?? spawner?.Spawn( runtime, c.Thread, args )?.Script;
			args.Clear();
			c.Return( spawned );
		} );
		// 0x101411f0: the entity's spawnArgs merged into the calling thread's (idDict::Copy, 0x101504f0: what's there already
		// is kept unless the entity has it). Its spawnArgs are its keys over its entityDef's.
		runtime.SetSystemNative( "copySpawnArgs", ( ref ScriptCall c ) =>
		{
			if ( c.Entity( 0 )?.Handler is not Doom3Entity entity )
				return;
			foreach ( var (key, value) in SpawnArgs( entity ) )
				c.Thread.SpawnArgs[key] = value;
		} );

		// 0x10142c50: whether an influence (idTarget_SetInfluence) has hold of the player, during which monsters look for
		// nobody. The mount has none of those.
		runtime.SetSystemNative( "influenceActive", static ( ref ScriptCall c ) => c.Return( 0f ) );

		// What blows up without a projectile, such as a trite: from where, by what, whose it is, whom it leaves out, the
		// damage and how much of it.
		runtime.SetSystemNative( "radiusDamage", ( ref ScriptCall c ) =>
		{
			var by = ObjectOf( c.Entity( 2 ) ) ?? ObjectOf( c.Entity( 1 ) );
			if ( by?.Components.Get<Doom3Entity>()?.Game?.FindDamage( c.String( 4 ) ) is { } splash )
				Doom3Projectile.RadiusDamage( system.Scene, c.Vector( 0 ), splash, c.Float( 5 ), by, null, ObjectOf( c.Entity( 3 ) ) );
		} );

		Doom3Trace.AddNatives( runtime, system );
	}

	/// <summary>An entity's spawnArgs: its entityDef's keys (and those it inherits) under its own.</summary>
	internal static Dictionary<string, string> SpawnArgs( Doom3Entity entity )
	{
		var args = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var decls = entity.Game?.Decls;
		if ( decls is not null && entity.Key( "classname" ) is { } name && decls.Entities.GetValueOrDefault( name.ToLowerInvariant() ) is { } def )
			foreach ( var key in decls.KeysOf( def ) )
				if ( !key.Equals( "inherit", StringComparison.OrdinalIgnoreCase ) )
					args[key] = entity.Game.SpawnArgOf( def, key );
		foreach ( var (key, value) in entity.Keys )
			args[key] = value;
		return args;
	}

	/// <summary>
	/// The object of a script entity: a map entity's, a player's (<see cref="Doom3PlayerScript"/>, an activator), or that of
	/// an NPC of the engine's (<see cref="Doom3NpcScript"/>, an enemy).
	/// </summary>
	internal static GameObject ObjectOf( ScriptEntity entity ) => entity?.Handler switch
	{
		Doom3Entity mapped => mapped.IsValid() ? mapped.GameObject : null,
		Doom3PlayerScript player => player.Player,
		Doom3NpcScript npc => npc.GameObject,
		_ => null,
	};

	/// <summary>Health set by scripts on entities that take no damage (see <c>setHealth</c>).</summary>
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Doom3Entity, KeptHealth> keptHealth = new();

	sealed class KeptHealth
	{
		public float Value;
	}

	public static bool TryCall( Doom3Entity entity, ref ScriptCall c )
	{
		// A light's own events, and colour, which idLight has its own SetColor / GetColor for; then shader parms.
		if ( Doom3Light.Of( entity ) is { } light && light.TryCall( ref c ) )
			return true;
		if ( Doom3ShaderParms.TryCall( entity, ref c ) )
			return true;
		if ( Doom3SoundEmitter.TryCall( entity, ref c ) )
			return true;
		var go = entity.GameObject;
		// What's bound to an actor isn't under it, so its place in its master isn't its object's local one.
		var follower = go.Components.Get<Doom3JointFollower>();
		switch ( c.Name )
		{
			// 0x10022cd0: its world origin made local to its bind master.
			case "getOrigin":
				c.Return( follower?.Offset.Position ?? go.LocalPosition );
				return true;
			// 0x10022cc0 → SetOrigin 0x10022430: in its master's space when bound.
			case "setOrigin":
				Doom3Light.Of( entity )?.Follow();
				if ( follower is not null )
					follower.Put( follower.Offset.WithPosition( c.Vector( 0 ) ) );
				else
					go.LocalPosition = c.Vector( 0 );
				return true;
			// 0x1001caa0
			case "getWorldOrigin":
				c.Return( go.WorldPosition );
				return true;
			// 0x10022c90: made local to its master, then SetOrigin.
			case "setWorldOrigin":
				Doom3Light.Of( entity )?.Follow();
				go.WorldPosition = c.Vector( 0 );
				follower?.StayHere();
				return true;
			case "getAngles":
			{
				// 0x1001f610: the physics' world axis (GetAxis( 0 )) turned to angles, not the angles in its master.
				// Doom 3's angles are pitch (down positive), yaw, roll, as s&box's are.
				var angles = go.WorldRotation.Angles();
				c.Return( new Vector3( angles.pitch, angles.yaw, angles.roll ) );
				return true;
			}
			case "setAngles":
			{
				// 0x10022d10: angles to an axis, SetAxis (in its master's space when bound).
				var v = c.Vector( 0 );
				Doom3Light.Of( entity )?.Follow();
				var turn = new Angles( v.x, v.y, v.z ).ToRotation();
				if ( follower is not null )
					follower.Put( follower.Offset.WithRotation( turn ) );
				else
					go.LocalRotation = turn;
				go.Components.Get<Doom3BindPosition>()?.Keep();
				return true;
			}
			// 0x1004fe00 / 0x1001ca70: the class's Hide / Show (see SetHidden). Through the sync system, which keeps the
			// flag for clients that join later and sends it to the others.
			case "hide":
				Doom3EntitySync.Hide( entity, true );
				return true;
			case "show":
				Doom3EntitySync.Hide( entity, false );
				return true;
			// 0x1001ca50: fl.hidden.
			case "isHidden":
				c.Return( entity.IsHidden );
				return true;
			// idClass::Event_Remove (0x100dd400) posts its removal for 0 ms, so the game deletes it once the threads already
			// due this frame have run: the probe's entity was still there for the rest of the removing thread's run (see
			// ScriptRuntime.RunLater).
			case "remove":
				if ( c.Runtime is { } runtime && c.Thread is { } thread )
					runtime.RunLater( entity.Script, Doom3PostedEvents.ImmediateRemove, thread.Owner );
				else
					entity.Remove();
				return true;
			// 0x1001f6b0, 0x1001f710, 0x1001f730: the size, mins and maxs of its physics' bounds in its own space (GetBounds),
			// here those of what it collides with, else of what it draws; nothing gives zero.
			case "getSize":
				c.Return( LocalBounds( entity ).Size );
				return true;
			case "getMins":
				c.Return( LocalBounds( entity ).Mins );
				return true;
			case "getMaxs":
				c.Return( LocalBounds( entity ).Maxs );
				return true;
			// 0x1001c9d0 → idEntity::SetModel (0x100241d0): what's drawn, not what it collides with. See Doom3Spawner.SetModel.
			case "setModel":
				Doom3Spawner.Get( entity.Scene )?.SetModel( entity, c.String( 0 ) );
				return true;
			// 0x10022880: bound to a joint of its master, which it's kept on if that's an actor (Doom3JointFollower), else to
			// the whole master, as MapBuilder does for the bindToJoint key; orientated (the third argument) or not, as bind and
			// bindPosition.
			case "bindToJoint":
				if ( c.Entity( 0 )?.Handler is Doom3Entity jointMaster && jointMaster.IsValid() && !IsBoundUnder( jointMaster.GameObject, go ) )
				{
					entity.Bind( jointMaster, c.String( 1 ) );
					if ( c.Float( 2 ) == 0 )
						(go.Components.Get<Doom3BindPosition>() ?? go.AddComponent<Doom3BindPosition>()).Keep();
					else
						go.Components.Get<Doom3BindPosition>()?.Destroy();
				}
				return true;
			// idEntity::Event_StartFx (0x1001ce00): idEntityFx::StartFx( fx, no origin, no axis, this, bind ), see Doom3Fx.StartFx.
			case "startFx":
				Doom3Fx.StartFx( entity, c.String( 0 ) );
				return true;
			// Not one of idEntity's events: each class answers EV_Activate itself (ProcessEvent, at once).
			case "activate":
				entity.Activate( ObjectOf( c.Entity( 0 ) ) );
				return true;
			// 0x1001f3e0 → ActivateTargets 0x1001f100.
			case "activateTargets":
				entity.ActivateTargets( ObjectOf( c.Entity( 0 ) ) );
				return true;
			// 0x1001f3f0: how many targets were found when the map spawned.
			case "numTargets":
				c.Return( (float)entity.ResolvedTargets.Count );
				return true;
			case "getTarget":
			{
				// 0x1001f410: the index truncated (ftol); out of range, or removed since, is null.
				int index = (int)c.Float( 0 );
				var targets = entity.ResolvedTargets;
				var name = index >= 0 && index < targets.Count ? targets[index] : null;
				c.Return( Doom3ScriptSystem.Get( entity.Scene )?.Find( name, go )?.Script );
				return true;
			}
			// Resurrection of Evil's (d3xp 0x10022570): any of its targets, but the one named if there are others.
			case "randomTarget":
			{
				var but = c.String( 0 );
				bool hasOthers = entity.TargetEntities().Skip( 1 ).Any();
				c.Return( AnyTarget( entity, x => !hasOthers || !string.Equals( x.EntityName, but, StringComparison.OrdinalIgnoreCase ) ) );
				return true;
			}
			// 0x1001f850: the spawnArg (map key, else the entityDef's), "" when there's none.
			case "getKey":
				c.Return( Value( entity, c.String( 0 ) ) ?? "" );
				return true;
			// 0x1001f800: the next of the keys that start so, in their order, after one of them ("" for the first).
			case "getNextKey":
			{
				var last = c.String( 1 );
				var prefix = c.String( 0 );
				var keys = KeysOf( entity ).Where( x => x.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ).ToList();
				c.Return( keys.ElementAtOrDefault( keys.FindIndex( x => x.Equals( last, StringComparison.OrdinalIgnoreCase ) ) + 1 ) ?? "" );
				return true;
			}
			// 0x100512c0: any of the path_* entities it targets.
			case "randomPath" when entity.SpawnClass == "idPathCorner":
				c.Return( AnyTarget( entity, x => x.SpawnClass == "idPathCorner" ) );
				return true;
			// 0x1001cc70: GetFloat, atof.
			case "getFloatKey":
				c.Return( LeadingNumber( Value( entity, c.String( 0 ) ), false ) );
				return true;
			// 0x1001cc40: GetInt, atoi.
			case "getIntKey":
				c.Return( LeadingNumber( Value( entity, c.String( 0 ) ), true ) );
				return true;
			case "getVectorKey":
				c.Return( Vector( Value( entity, c.String( 0 ) ) ) );
				return true;
			// idAI's alone in the Steam base gamex86.dll (its table at 0x101e45a8; idEntity's table 0x101e2510 and idMoveable's
			// 0x101e3270 have neither): getHealth 0x100bf110; setHealth 0x100c0580 sets the health (+0xBC) to ftol of the
			// value, sets bit 4 of the flags at +0xC0 (taken to be fl.takedamage) and a dead flag at +0x1448 from its sign.
			// The mount answers them on anything: what takes damage has its own health (a moveable's Doom3Damageable, whose
			// takedamage it leaves alone, as the game has no setHealth on moveables); for anything else the value is only
			// kept for getHealth, as nothing damages it in the mount (not kept in a save).
			case "getHealth":
				c.Return( go.Components.Get<Sandbox.Component.IDamageable>() is { } hurtable ? MathF.Truncate( hurtable.Health )
					: keptHealth.TryGetValue( entity, out var kept ) ? kept.Value : LeadingNumber( Value( entity, "health" ), true ) );
				return true;
			case "setHealth":
				if ( go.Components.Get<Sandbox.Component.IDamageable>() is { } damageable )
					damageable.Health = (int)c.Float( 0 );
				else
					keptHealth.AddOrUpdate( entity, new KeptHealth { Value = (int)c.Float( 0 ) } );
				return true;
			// idMoveable's (its event table 0x101e3270, handler 0x10057490; idBarrel and idExplodingBarrel inherit it): whether
			// the moveable damages what it hits (a flag at +0x51B, Collide's def_damage), not whether it takes damage.
			// mc_underground's crane loads turn it off.
			case "enableDamage" when go.Components.Get<Doom3Damageable>() is { } moveable:
				moveable.CanDamage = c.Float( 0 ) != 0;
				return true;
			// 0x1001cac0, 0x1001cb00 and those that read them (0x1001cb20): of what physics moves here.
			case "setLinearVelocity" when go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is not null:
				entity.SetLinearVelocity( c.Vector( 0 ) );
				return true;
			case "setAngularVelocity" when go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is not null:
				entity.SetAngularVelocity( c.Vector( 0 ) );
				return true;
			case "getLinearVelocity" when go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is { } moving:
				c.Return( moving.Velocity );
				return true;
			case "getAngularVelocity" when go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is { } spinning:
				c.Return( spinning.AngularVelocity );
				return true;
			// 0x1001f880
			case "getEntityKey":
				c.Return( Doom3ScriptSystem.Get( entity.Scene )?.Find( Value( entity, c.String( 0 ) ), go )?.Script );
				return true;
			// RoE's: only names it, and the entity's next activation plays it (dhewm3, erebus1's generators).
			case "setAnimation" when entity.SpawnClass == "idAnimated":
				Doom3EntitySync.SetKey( entity, "anim", c.String( 0 ) );
				return true;
			// 0x1001fcb0
			case "setSkin" when go.Components.Get<Doom3Animated>( FindMode.EverythingInSelf ) is { } animated:
				animated.SetSkin( c.String( 0 ) );
				return true;
			// 0x1001cc30: spawnArgs.Set and nothing else.
			case "setKey":
				Doom3EntitySync.SetKey( entity, c.String( 0 ), c.String( 1 ) );
				// A door reads its lock from the "locked" spawnArg each time (0x1005f000), so this changes it.
				if ( c.String( 0 ).Equals( "locked", StringComparison.OrdinalIgnoreCase ) && entity.Components.Get<Doom3Door>() is { } door )
					door.Locked = (int)LeadingNumber( c.String( 1 ), true );
				return true;
			// 0x100228b0 / 0x100228c0: Bind( master, orientated ), orientated for bind and not for bindPosition, which
			// moves with its master but doesn't turn with it. It stays where it is in the world.
			case "bind":
			case "bindPosition":
				// Never into what's bound to it (the mount's own guard; the game's InitBind, 0x100219a0, wasn't decoded).
				if ( c.Entity( 0 )?.Handler is Doom3Entity master && master.IsValid() && !IsBoundUnder( master.GameObject, go ) )
				{
					entity.Bind( master );
					if ( c.Name == "bindPosition" )
						(go.Components.Get<Doom3BindPosition>() ?? go.AddComponent<Doom3BindPosition>()).Keep();
					else
						go.Components.Get<Doom3BindPosition>()?.Destroy();
				}
				return true;
			// 0x1001f5c0.
			case "unbind":
				entity.Unbind();
				return true;
			case "restorePosition":
			{
				// gamex86.dll 0x1001f8f0: back to its "origin" key, turned by its "rotation" key or else its "angle" yaw.
				// The game hands those to Teleport, which for a bound entity would be in its master; scripts unbind
				// first, and the mount uses the world.
				var spawn = new Formats.MapEntity( new Dictionary<string, string>( entity.Keys, StringComparer.OrdinalIgnoreCase ) );
				Doom3Light.Of( entity )?.Follow();
				go.WorldPosition = spawn.Origin;
				go.WorldRotation = spawn.Get( "rotation" ) is not null ? spawn.Rotation : Rotation.FromYaw( spawn.Float( "angle" ) );
				return true;
			}
		}
		return false;
	}

	/// <summary>A key of the entity in the map, or of its entityDef.</summary>
	internal static string Value( Doom3Entity entity, string key )
	{
		if ( entity.Key( key ) is { } value )
			return value;
		var decls = entity.Game?.Decls;
		var def = entity.Key( "classname" ) is { } name ? decls?.Entities.GetValueOrDefault( name.ToLowerInvariant() ) : null;
		return def is null ? null : entity.Game.SpawnArgOf( def, key );
	}

	static float Number( string text ) =>
		text is not null && float.TryParse( text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value ) ? value : 0;

	internal static Vector3 Vector( string text )
	{
		var parts = (text ?? "").Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		return new Vector3( parts.Length > 0 ? Number( parts[0] ) : 0, parts.Length > 1 ? Number( parts[1] ) : 0, parts.Length > 2 ? Number( parts[2] ) : 0 );
	}

	/// <summary>
	/// atof / atoi of the leading number of a key's value (0 when there's none), as idDict::GetFloat / GetInt read
	/// spawnArgs.
	/// </summary>
	internal static float LeadingNumber( string text, bool whole )
	{
		if ( string.IsNullOrEmpty( text ) )
			return 0;
		int i = 0;
		while ( i < text.Length && char.IsWhiteSpace( text[i] ) )
			i++;
		int start = i;
		if ( i < text.Length && text[i] is '+' or '-' )
			i++;
		while ( i < text.Length && char.IsAsciiDigit( text[i] ) )
			i++;
		if ( !whole )
		{
			if ( i < text.Length && text[i] == '.' )
			{
				i++;
				while ( i < text.Length && char.IsAsciiDigit( text[i] ) )
					i++;
			}
			if ( i < text.Length && text[i] is 'e' or 'E' )
			{
				int mark = i++;
				if ( i < text.Length && text[i] is '+' or '-' )
					i++;
				if ( i < text.Length && char.IsAsciiDigit( text[i] ) )
					while ( i < text.Length && char.IsAsciiDigit( text[i] ) )
						i++;
				else
					i = mark;
			}
		}
		var number = text[start..i];
		if ( whole )
			return long.TryParse( number, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long n ) ? (int)n : 0;
		return float.TryParse( number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f ) ? f : 0;
	}

	/// <summary>
	/// The box around what an entity collides with in its own space (with what's <c>ricochet</c>, which collides through a
	/// child, see <see cref="Doom3Surfaces.RicochetBounds"/>), else around what it draws, else nothing.
	/// </summary>
	static BBox LocalBounds( Doom3Entity entity )
	{
		var go = entity.GameObject;
		var ricochet = Doom3Surfaces.RicochetBounds( go );
		if ( go.Components.Get<ModelCollider>() is { Model: { Physics: not null } collided } )
			return ricochet is { } r ? collided.PhysicsBounds.AddBBox( r ) : collided.PhysicsBounds;
		if ( ricochet is { } only )
			return only;
		if ( go.Components.Get<Doom3TriggerBase>() is { TouchedIn: { Size.Length: > 0 } touched } )
			return touched.Transform( go.WorldTransform.ToLocal( Transform.Zero ) );
		if ( go.Components.Get<BoxCollider>() is { } box )
			return new BBox( box.Center - box.Scale * 0.5f, box.Center + box.Scale * 0.5f );
		if ( go.Components.Get<ModelRenderer>() is { Model: { } drawn } )
			return drawn.Bounds;
		return new BBox( Vector3.Zero, Vector3.Zero );
	}

	static bool IsBoundUnder( GameObject go, GameObject master )
	{
		for ( var at = go; at.IsValid() && at != at.Scene; at = at.Parent )
			if ( at == master )
				return true;
		return false;
	}

	/// <summary>An entity's keys as the game has them: its own in the map, then those that only its entityDef has.</summary>
	internal static IEnumerable<string> KeysOf( Doom3Entity entity )
	{
		var decls = entity.Game?.Decls;
		var def = entity.Key( "classname" ) is { } name ? decls?.Entities.GetValueOrDefault( name.ToLowerInvariant() ) : null;
		return entity.Keys.Keys.Concat( def is null ? [] : decls.KeysOf( def ) ).Distinct( StringComparer.OrdinalIgnoreCase );
	}

	/// <summary>One of an entity's targets, at random among those asked for, or null.</summary>
	internal static ScriptEntity AnyTarget( Doom3Entity entity, Func<Doom3Entity, bool> which )
	{
		var found = entity.TargetEntities().Where( which ).ToArray();
		return found.Length == 0 ? null : found[Random.Shared.Next( found.Length )].Script;
	}

	/// <summary>
	/// The spawn classes whose Hide also takes their clip model out of collision. Every other class's Hide only stops it
	/// being drawn: a hidden trigger is still touched, a hidden func_rotating is still solid.
	/// </summary>
	/// <remarks>
	/// Base gamex86.dll, vtable slot 18: idStaticEntity 0x10050210 (with idFuncEmitter and idFuncSplat, which keep it),
	/// idMoveable 0x1005acd0 (with idBarrel, idExplodingBarrel), idMover 0x1005acd0 (with idElevator), and idDoor
	/// 0x1005eda0. Every other class has idEntity::Hide (0x10024320). The listed classes' Show puts the contents back
	/// (idStaticEntity 0x10052f80 if "solid", idMover 0x1005c5a0 if "solid", idMoveable 0x10057a10 unless "nonsolid"),
	/// which is how the map built their colliders in the first place. idAI's (0x100b9570, 0x100b95d0) and idAI_Vagary's,
	/// whose box and hitboxes <see cref="Doom3Actor"/> sees to.
	/// </remarks>
	static readonly HashSet<string> nonSolidWhenHidden = new( StringComparer.Ordinal )
	{
		"idAI", "idAI_Vagary",
		"idStaticEntity", "idFuncEmitter", "idFuncSplat", "idMoveable", "idBarrel", "idExplodingBarrel", "idMover", "idElevator", "idDoor"
	};

	/// <summary>
	/// What hiding turns off: its own renderers (GUI panels among them), lights and, for <see cref="nonSolidWhenHidden"/>,
	/// colliders, and those of children that aren't entities of their own (what's bound to it is). Trigger colliders stay
	/// on whatever the class.
	/// </summary>
	static IEnumerable<Component> Parts( Doom3Entity entity )
	{
		bool colliders = entity.SpawnClass is { } spawnClass && nonSolidWhenHidden.Contains( spawnClass );
		foreach ( var component in Below( entity.GameObject, entity.GameObject, colliders ) )
			yield return component;
	}

	static IEnumerable<Component> Below( GameObject go, GameObject top, bool colliders )
	{
		if ( go != top && go.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is not null )
			yield break;
		foreach ( var component in go.Components.GetAll<Component>( FindMode.EverythingInSelf ) )
			if ( component is Renderer or Light || colliders && component is Collider { IsTrigger: false } )
				yield return component;
		foreach ( var child in go.Children )
			foreach ( var component in Below( child, top, colliders ) )
				yield return component;
	}

	/// <summary>
	/// Shows or hides the entity on this machine only, once per change; the host goes through
	/// <see cref="Doom3EntitySync.Hide"/>, which calls this. Showing turns on what hiding turns off.
	/// </summary>
	/// <remarks>
	/// A map light is left to its <see cref="Doom3Light"/>: idLight's Hide (0x1004eca0) puts it at level 0 and its Show
	/// (0x1004ed30) turns it on, whatever <c>start_off</c> said, which the host does and sends (or every machine, for one
	/// that <paramref name="starts"/> hidden). A rigidbody's motion stops while it's hidden: the game's moveable keeps its
	/// physics but has no contents, and the engine's body would fall through the world without its collider. A hidden
	/// door's trigger is off too (idDoor::Hide disables its team's triggers).
	/// </remarks>
	internal static void SetHidden( Doom3Entity entity, bool hidden, bool starts = false )
	{
		// The parts of a network object may come to a client that joins as they were while the host had it hidden.
		if ( !entity.IsValid() || entity.IsHidden == hidden && !entity.IsProxy )
			return;
		entity.IsHidden = hidden;
		foreach ( var part in Parts( entity ).ToArray() )
		{
			if ( part is Light && part.Components.Get<Doom3Light>( FindMode.EverythingInSelf ) is not null )
				continue;
			part.Enabled = !hidden;
		}
		Doom3Light.Of( entity )?.EntityHidden( hidden, starts );

		// Decided from what it is rather than remembered, as nothing remembered at run time survives the map's scene being
		// saved and loaded again.
		if ( entity.Components.Get<Rigidbody>() is { } body && entity.SimulatesHere )
			body.MotionEnabled = !hidden && entity.Components.Get<Doom3Damageable>( FindMode.EverythingInSelf ) is not { IsStill: true };
		entity.Components.Get<Doom3Door>()?.HiddenChanged();
		entity.Components.Get<Doom3Actor>()?.HiddenChanged();
	}
}

/// <summary>
/// The game's signals (doom_defs.script's <c>SIG_*</c>), which a script waits for with <c>sys.onSignal</c> (see
/// <see cref="ScriptRuntime.Signal"/>).
/// </summary>
/// <remarks>
/// What raises each in base gamex86.dll (every caller of idEntity::Signal, 0x1001ef40, by the signal it pushes) and in
/// the mount:
/// <list type="bullet">
/// <item><c>SIG_TOUCH</c> (0): idEntity::TouchTriggers (0x1001f323, in the function idActivator's Think calls to touch
/// triggers) on each trigger touched, idPlayer's override of vtable slot 30 (0x100714a8; idEntity's returns false and takes a
/// trace and a velocity, taken to be Collide) on what the player ran into, and two places in idWeapon's code (0x100a4f48,
/// 0x100a536e, taken to be its melee). The mount: triggers and door triggers touched by a player.</item>
/// <item><c>SIG_USE</c> (1) and <c>SIG_DAMAGE</c> (4): nothing pushes them.</item>
/// <item><c>SIG_TRIGGER</c> (2): <c>sys.trigger</c> (0x101419bd), ActivateTargets (0x1001f17b), a GUI's <c>activate</c>
/// command (0x10024ae6), each before the activation; also two the mount hasn't got, taken to be an animation's frame
/// command (0x100cfc6f, in a switch beside sound and fx calls) and the console's <c>trigger</c> (0x100e3fcd).</item>
/// <item><c>SIG_REMOVED</c> (3): ~idEntity, after the destructor (0x1002f1cd).</item>
/// <item><c>SIG_BLOCKED</c> (5): 0x10024625, taken to be where a push is blocked (the code around it walks the team and
/// posts an event). Never raised in the mount, whose movers aren't blocked by anything; commoutside's lift waits for it only
/// to back off.</item>
/// <item><c>SIG_MOVER_POS1</c> to <c>SIG_MOVER_2TO1</c> (6 to 9): idMover_Binary::SetMoverState (0x1005b220, and the team
/// loop 0x1005b550) on each door of a team as it's closed, open, opening or closing.</item>
/// </list>
/// </remarks>
static class Doom3Signal
{
	public const int Touch = 0, Use = 1, Trigger = 2, Removed = 3, Damage = 4, Blocked = 5, MoverPos1 = 6, MoverPos2 = 7, Mover1To2 = 8, Mover2To1 = 9;

	/// <summary>Raise a signal on an entity, on the host, if a thread is waiting for it.</summary>
	public static void Raise( Doom3Entity entity, int signal )
	{
		if ( !Doom3EntitySync.IsAuthority || !entity.IsValid() || entity.ScriptIfMade is not { } script || !script.HasSignal( signal ) )
			return;
		Doom3ScriptSystem.Get( entity.Scene )?.ExistingRuntimeFor( entity )?.Signal( script, signal );
	}
}

/// <summary>
/// An entity bound with <c>bindPosition</c>: it moves with what it's bound to but doesn't turn with it (idEntity::Bind
/// with orientated false, gamex86.dll 0x100228c0). It's a child of its master like any bound entity, and keeps the turn it
/// had in the world when it was bound (or last had its angles set) whatever its master does.
/// </summary>
[Title( "Doom 3 Bind Position" ), Category( "Doom 3" ), Icon( "push_pin" )]
public sealed class Doom3BindPosition : Component
{
	[Property] public Rotation Turn { get; set; } = Rotation.Identity;

	/// <summary>Keeps the turn it has in the world now.</summary>
	public void Keep() => Turn = WorldRotation;

	protected override void OnUpdate()
	{
		// The host moves it; clients are given where it is in its master.
		if ( Doom3EntitySync.IsAuthority )
			WorldRotation = Turn;
	}
}
