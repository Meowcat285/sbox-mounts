using IdTech4.Scripting;

namespace IdTech4;

/// <summary>What reacts to being targeted, as the game's entities do to <c>activate</c>.</summary>
public interface IDoom3Activatable
{
	void Activate( GameObject activator );
}

/// <summary>A component that answers some of the events that scripts call on its entity.</summary>
public interface IDoom3ScriptEvents
{
	/// <summary>Answer a call, or return false to leave it to others.</summary>
	bool OnScriptEvent( ref ScriptCall call );

	/// <summary>Whether a script that <c>sys.waitFor</c>s the entity has to keep waiting.</summary>
	bool IsScriptBusy => false;

	/// <summary>A script started to <c>sys.waitFor</c> the entity: whether it has to wait (then while <see cref="IsScriptBusy"/>).</summary>
	bool StartScriptWait() => IsScriptBusy;
}

/// <summary>
/// A map entity's name, keys and what it targets, so that triggers, doors and scripts can find it. The game's targets
/// are every key that starts with <c>target</c>.
/// </summary>
[Title( "Doom 3 Entity" ), Category( "Doom 3" ), Icon( "label" )]
public sealed class Doom3Entity : Component, IScriptEventHandler
{
	[Property] public string EntityName { get; set; }
	[Property] public List<string> Targets { get; set; } = [];

	/// <summary>The entity's own keys in the map, which scripts read with <c>getKey</c>.</summary>
	[Property] public Dictionary<string, string> Keys { get; set; } = [];

	/// <summary>The mount whose scripts this runs, by its ident.</summary>
	[Property] public string Mount { get; set; }

	/// <summary>The worldspawn of a map, which starts the map's script.</summary>
	[Property] public bool IsWorld { get; set; }

	ScriptEntity script;

	/// <summary>The entity's GUIs (its <c>gui</c>, <c>gui2</c>, <c>gui3</c> and those its materials name), as they're enabled.</summary>
	public List<Doom3Gui> Guis { get; } = [];

	internal void AddGui( Doom3Gui gui )
	{
		if ( !Guis.Contains( gui ) )
			Guis.Add( gui );
	}

	internal void RemoveGui( Doom3Gui gui ) => Guis.Remove( gui );

	/// <summary>Its GUIs' <c>onTrigger</c> runs, as the game's TriggerGuis (gamex86.dll 0x1001c9a0) does.</summary>
	public void TriggerGuis()
	{
		foreach ( var gui in Guis.ToArray() )
			if ( gui.IsValid() )
				gui.Trigger();
	}

	/// <summary>What scripts see of this entity, made the first time they need it.</summary>
	public ScriptEntity Script => script ??= new ScriptEntity( EntityName ?? GameObject.Name, this );

	internal IdTech4Mount Game => Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount;

	public string Key( string key ) => Keys?.GetValueOrDefault( key );

	protected override void OnEnabled() => Doom3ScriptSystem.Get( Scene )?.Register( this );

	protected override void OnDisabled()
	{
		Doom3ScriptSystem.Get( Scene )?.Unregister( this );
		if ( script is not null )
			script.IsRemoved = true;
	}

	protected override void OnStart()
	{
		if ( IsWorld )
			Doom3ScriptSystem.Get( Scene )?.StartMap( this );
	}

	/// <summary>
	/// Activate everything that this targets. From idEntity::ActivateTargets (gamex86.dll 0x1001f100), each target's GUIs
	/// are triggered too.
	/// </summary>
	public void ActivateTargets( GameObject activator )
	{
		foreach ( var target in Targets )
			Activate( Scene, target, activator, triggerGuis: true );
	}

	/// <summary>What a trigger does when it goes off: activate its targets, then run its script.</summary>
	public void Fire( GameObject activator )
	{
		ActivateTargets( activator );
		CallScript();
	}

	/// <summary>
	/// Run the script function that the <c>call</c> key names, as triggers do once they've activated their targets
	/// (that order is assumed).
	/// </summary>
	public void CallScript()
	{
		if ( Key( "call" ) is { Length: > 0 } function )
			Doom3ScriptSystem.Get( Scene )?.Call( this, function, "call" );
	}

	/// <summary>Do what being activated does to this entity.</summary>
	public void Activate( GameObject activator )
	{
		foreach ( var activatable in Components.GetAll<IDoom3Activatable>() )
			activatable.Activate( activator );
	}

	/// <summary>Activate every entity with a name, and trigger their GUIs if asked.</summary>
	public static void Activate( Scene scene, string name, GameObject activator, bool triggerGuis = false )
	{
		if ( scene is null || string.IsNullOrEmpty( name ) )
			return;
		foreach ( var entity in scene.GetAllComponents<Doom3Entity>().Where( x => string.Equals( x.EntityName, name, StringComparison.OrdinalIgnoreCase ) ).ToArray() )
		{
			entity.Activate( activator );
			if ( triggerGuis )
				entity.TriggerGuis();
		}
	}

	/// <summary>The player that a collider belongs to, if any.</summary>
	public static PlayerController PlayerOf( Collider other ) =>
		other.IsValid() ? other.GameObject.Components.GetInAncestorsOrSelf<PlayerController>() : null;

	bool IScriptEventHandler.TryCall( ref ScriptCall call )
	{
		foreach ( var handler in Components.GetAll<IDoom3ScriptEvents>( FindMode.EverythingInSelf ) )
			if ( handler.OnScriptEvent( ref call ) )
				return true;
		if ( Doom3Gui.EntityEvent( this, ref call ) )
			return true;
		return Doom3EntityEvents.TryCall( this, ref call );
	}

	bool IScriptEventHandler.IsBusy => Components.GetAll<IDoom3ScriptEvents>( FindMode.EverythingInSelf ).Any( x => x.IsScriptBusy );

	bool IScriptEventHandler.StartWaiting()
	{
		bool wait = false;
		foreach ( var handler in Components.GetAll<IDoom3ScriptEvents>( FindMode.EverythingInSelf ) )
			wait |= handler.StartScriptWait();
		return wait;
	}
}
