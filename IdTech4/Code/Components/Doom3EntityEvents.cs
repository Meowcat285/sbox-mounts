using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// Script events that every entity answers, and the <c>sys.</c> events that need the scene. What each does is taken
/// from <c>doom_events.script</c>'s comments unless noted; none was checked in gamex86.dll yet.
/// </summary>
static class Doom3EntityEvents
{
	public static void AddSystemNatives( ScriptRuntime runtime, Doom3ScriptSystem system )
	{
		// From idThread::Event_Trigger (gamex86.dll 0x101419b0): activated with the player as the activator, then its GUIs
		// are triggered.
		runtime.SetSystemNative( "trigger", ( ref ScriptCall c ) =>
		{
			if ( c.Entity( 0 )?.Handler is Doom3Entity entity && entity.IsValid() )
			{
				entity.Activate( Player( system.Scene ) );
				entity.TriggerGuis();
			}
		} );
	}

	static GameObject Player( Scene scene ) => scene.GetAllComponents<PlayerController>().FirstOrDefault()?.GameObject;

	public static bool TryCall( Doom3Entity entity, ref ScriptCall c )
	{
		var go = entity.GameObject;
		switch ( c.Name )
		{
			case "getOrigin":
				c.Return( go.LocalPosition );
				return true;
			case "setOrigin":
				go.LocalPosition = c.Vector( 0 );
				return true;
			case "getWorldOrigin":
				c.Return( go.WorldPosition );
				return true;
			case "setWorldOrigin":
				go.WorldPosition = c.Vector( 0 );
				return true;
			case "getAngles":
			{
				// Doom 3's angles are pitch (down positive), yaw, roll, as s&box's are.
				var angles = go.LocalRotation.Angles();
				c.Return( new Vector3( angles.pitch, angles.yaw, angles.roll ) );
				return true;
			}
			case "setAngles":
			{
				var v = c.Vector( 0 );
				go.LocalRotation = new Angles( v.x, v.y, v.z ).ToRotation();
				return true;
			}
			// Through the sync system, which keeps the flag for clients that join later and sends it to the others.
			case "hide":
				Doom3EntitySync.Hide( entity, true );
				return true;
			case "show":
				Doom3EntitySync.Hide( entity, false );
				return true;
			case "isHidden":
				c.Return( IsHidden( entity ) );
				return true;
			case "remove":
				Remove( entity, c.Runtime );
				return true;
			case "activate":
				entity.Activate( (c.Entity( 0 )?.Handler as Doom3Entity)?.GameObject );
				return true;
			case "activateTargets":
				entity.ActivateTargets( (c.Entity( 0 )?.Handler as Doom3Entity)?.GameObject );
				return true;
			case "numTargets":
				c.Return( (float)entity.Targets.Count );
				return true;
			case "getTarget":
			{
				int index = (int)c.Float( 0 );
				var name = index >= 0 && index < entity.Targets.Count ? entity.Targets[index] : null;
				c.Return( Doom3ScriptSystem.Get( entity.Scene )?.Find( name, go )?.Script );
				return true;
			}
			case "getKey":
				c.Return( Value( entity, c.String( 0 ) ) ?? "" );
				return true;
			case "getFloatKey":
				c.Return( Number( Value( entity, c.String( 0 ) ) ) );
				return true;
			case "getIntKey":
				c.Return( (float)(int)Number( Value( entity, c.String( 0 ) ) ) );
				return true;
			case "getVectorKey":
				c.Return( Vector( Value( entity, c.String( 0 ) ) ) );
				return true;
			case "getEntityKey":
				c.Return( Doom3ScriptSystem.Get( entity.Scene )?.Find( Value( entity, c.String( 0 ) ), go )?.Script );
				return true;
			case "setKey":
				entity.Keys[c.String( 0 )] = c.String( 1 );
				return true;
			case "bind":
			case "bindPosition":
				if ( c.Entity( 0 )?.Handler is Doom3Entity master && master.IsValid() )
					go.SetParent( master.GameObject, true );
				return true;
			case "unbind":
				go.SetParent( null, true );
				return true;
			case "restorePosition":
			{
				// gamex86.dll 0x1001f8f0: back to its "origin" key, turned by its "rotation" key or else its "angle" yaw.
				// The game hands those to Teleport, which for a bound entity would be in its master; scripts unbind
				// first, and the mount uses the world.
				var spawn = new Formats.MapEntity( new Dictionary<string, string>( entity.Keys, StringComparer.OrdinalIgnoreCase ) );
				go.WorldPosition = spawn.Origin;
				go.WorldRotation = spawn.Get( "rotation" ) is not null ? spawn.Rotation : Rotation.FromYaw( spawn.Float( "angle" ) );
				return true;
			}
		}
		return false;
	}

	/// <summary>A key of the entity in the map, or of its entityDef.</summary>
	static string Value( Doom3Entity entity, string key )
	{
		if ( entity.Key( key ) is { } value )
			return value;
		var decls = entity.Game?.Decls;
		var def = entity.Key( "classname" ) is { } name ? decls?.Entities.GetValueOrDefault( name.ToLowerInvariant() ) : null;
		return def is null ? null : decls.ValueOf( def, key );
	}

	static float Number( string text ) =>
		text is not null && float.TryParse( text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value ) ? value : 0;

	static Vector3 Vector( string text )
	{
		var parts = (text ?? "").Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		return new Vector3( parts.Length > 0 ? Number( parts[0] ) : 0, parts.Length > 1 ? Number( parts[1] ) : 0, parts.Length > 2 ? Number( parts[2] ) : 0 );
	}

	/// <summary>
	/// What makes the entity seen and solid: its own renderers, lights and colliders, and those of children that aren't
	/// entities of their own (what's bound to it is).
	/// </summary>
	static IEnumerable<Component> Parts( Doom3Entity entity )
	{
		foreach ( var component in entity.GameObject.Components.GetAll<Component>( FindMode.EverythingInSelf ) )
			if ( component is Renderer or Light or Collider )
				yield return component;
		foreach ( var child in entity.GameObject.Children )
			foreach ( var component in Below( child ) )
				yield return component;
	}

	static IEnumerable<Component> Below( GameObject go )
	{
		if ( go.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is not null )
			yield break;
		foreach ( var component in go.Components.GetAll<Component>( FindMode.EverythingInSelf ) )
			if ( component is Renderer or Light or Collider )
				yield return component;
		foreach ( var child in go.Children )
			foreach ( var component in Below( child ) )
				yield return component;
	}

	/// <summary>Shows or hides the entity on this machine only; the host goes through <see cref="Doom3EntitySync.Hide"/>, which calls this.</summary>
	internal static void SetHidden( Doom3Entity entity, bool hidden )
	{
		foreach ( var part in Parts( entity ) )
			part.Enabled = !hidden;
	}

	internal static bool IsHidden( Doom3Entity entity ) => Parts( entity ).FirstOrDefault() is { } part && !part.Enabled;

	static void Remove( Doom3Entity entity, ScriptRuntime runtime )
	{
		var script = entity.Script;
		script.IsRemoved = true;
		runtime.KillThreadsOf( script );
		runtime.StartMethod( script, "destroy" );
		// Clients remove their own copy of it when the host tells them.
		Doom3EntitySync.Get( entity.Scene )?.Removed( entity );
		entity.GameObject.Destroy();
	}
}
