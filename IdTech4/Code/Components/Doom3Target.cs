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
/// starts with <c>gui_</c> its GUIs' state gets it too. What the game then reads again from the changed keys
/// (UpdateChangeableSpawnArgs: colour, shader parms...) waits for those to be done.</item>
/// <item><c>idTarget_CallObjectFunction</c> (0x10099d90): every target with a script object runs that object's
/// function named by the <c>call</c> key on itself, at once (idThread::Start). Targets without an object are skipped.</item>
/// <item>The player's (<c>idTarget_EnableLevelWeapons</c>, <c>_RemoveWeapons</c>, <c>_Tip</c>, <c>_GiveEmail</c>,
/// <c>_GiveSecurity</c>, <c>_SetPrimaryObjective</c>, <c>_EnableStamina</c>, <c>_LevelTrigger</c>, <c>idObjective</c>,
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
			{
				var targets = entity.TargetEntities().ToArray();
				scripts?.Post( this, 0, () =>
				{
					foreach ( var target in targets )
						if ( target.IsValid() )
							target.Remove();
					entity.Remove();
				} );
				break;
			}
			case "idTarget_Show":
				foreach ( var target in entity.TargetEntities().ToArray() )
					Doom3EntitySync.Hide( target, false );
				scripts?.Post( this, 0, entity.Remove );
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
				target.Keys[key] = value;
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
public sealed class Doom3Activator : Component, IDoom3Activatable
{
	[Property] public bool On { get; set; } = true;
	[Property] public bool StayOn { get; set; }

	const float HalfSize = 4;

	public void Activate( GameObject activator ) => On = !On;

	protected override void OnFixedUpdate()
	{
		if ( !On || !Doom3EntitySync.IsAuthority )
			return;
		var box = new BBox( WorldPosition - new Vector3( HalfSize ), WorldPosition + new Vector3( HalfSize ) );
		bool touched = false;
		foreach ( var trigger in Scene.GetAllComponents<Doom3Trigger>().ToArray() )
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
		if ( touched && !StayOn )
			On = false;
	}
}
