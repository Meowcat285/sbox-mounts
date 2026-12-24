namespace IdTech4;

/// <summary>
/// What every Doom 3 trigger has (idTrigger): the <c>enable</c> and <c>disable</c> events (gamex86.dll 0x1009c970 /
/// 0x1001aca0 → vtable Enable 0x1009c860 / Disable 0x1009c890) give its clip model the trigger contents or none, so a
/// disabled trigger can't be touched but can still be activated. Hiding doesn't change that (idTrigger has idEntity::Hide,
/// 0x10024320). Only the host's state matters: clients' triggers never go off.
/// </summary>
public abstract class Doom3TriggerBase : Component, IDoom3ScriptEvents, IDoom3Saved
{
	string IDoom3Saved.StateName => "trigger";

	void IDoom3Saved.KeepState( Doom3StateFields state ) => KeepState( state );

	private protected virtual void KeepState( Doom3StateFields state )
	{
		Touchable = state.Value( "touchable", Touchable );
		int number = state.Value( "owner", owner?.Handler is Doom3Entity { Number: > 0 } by ? by.Number : 0 );
		if ( state.IsReading )
			owner = number > 0 ? Doom3EntitySync.Get( Scene )?.EntityOf( number )?.Script : null;
	}

	/// <summary>Whether triggers may go off here: on the host, and not while the map waits to be put back from a save.</summary>
	private protected bool GoesOff => Doom3EntitySync.IsAuthority && Scripts is not { IsHeld: true };

	/// <summary>Whether touching it does anything (the trigger contents).</summary>
	[Property] public bool Touchable { get; set; } = true;

	/// <summary>The box in the world round all of it, worked out again where it has moved with what it's bound to; empty without brushes.</summary>
	public BBox TouchedIn
	{
		get
		{
			if ( touchedAt == WorldTransform )
				return touchedIn;
			touchedAt = WorldTransform;
			pieces = [.. Components.GetAll<Collider>( FindMode.EverythingInSelf ).Where( x => x.IsTrigger ).Select( x => LocalBox( x ).Transform( WorldTransform ) )];
			return touchedIn = pieces.Length > 0 ? BBox.FromBoxes( pieces ) : default;
		}
	}

	/// <summary>Whether a box in the world is in one of its brushes, each taken as its box.</summary>
	public bool Touches( BBox box )
	{
		if ( !TouchedIn.Overlaps( box ) )
			return false;
		foreach ( var piece in pieces )
			if ( piece.Overlaps( box ) )
				return true;
		return false;
	}

	static BBox LocalBox( Collider collider ) => collider switch
	{
		BoxCollider box => BBox.FromPositionAndSize( box.Center, box.Scale ),
		HullCollider { Type: HullCollider.PrimitiveType.Points } hull => BBox.FromPoints( hull.Points ),
		HullCollider round => BBox.FromPositionAndSize( round.Center, new Vector3( round.Radius * 2, round.Radius * 2, round.Height ) ),
		_ => default,
	};

	Transform? touchedAt;
	BBox touchedIn;
	BBox[] pieces = [];

	/// <summary>The game time now, in milliseconds (the game's gameLocal.time).</summary>
	protected int Now => Doom3ScriptSystem.Get( Scene )?.EventTime ?? 0;

	protected Doom3ScriptSystem Scripts => Doom3ScriptSystem.Get( Scene );

	protected Doom3Entity Entity => Components.Get<Doom3Entity>();

	/// <summary>crandom(): a random number from -1 to 1.</summary>
	protected static float CRandom() => Game.Random.Float( -1, 1 );

	/// <summary>Seconds to whole milliseconds, rounded to nearest as the game's fistp does.</summary>
	protected static int Milliseconds( float seconds ) => (int)MathF.Round( seconds * 1000 );

	/// <summary>
	/// The name the game would give an activator: its map entity's name, or <c>player1</c> for a player (the campaign's
	/// player entity; every player of a session is taken to be it).
	/// </summary>
	protected static string NameOf( GameObject activator )
	{
		if ( !activator.IsValid() )
			return null;
		if ( activator.Components.GetInAncestorsOrSelf<PlayerController>() is not null )
			return "player1";
		return activator.Components.Get<Doom3Entity>()?.EntityName ?? activator.Name;
	}

	public virtual bool OnScriptEvent( ref Scripting.ScriptCall call )
	{
		switch ( call.Name )
		{
			case "enable":
				SetTouchable( true );
				return true;
			case "disable":
				SetTouchable( false );
				return true;
			// 0x1001f5d0
			case "setOwner":
				owner = call.Entity( 0 );
				return true;
		}
		return false;
	}

	/// <summary>Who doesn't touch it, such as an archvile its own flames (0x1001f2b7), if anyone.</summary>
	Scripting.ScriptEntity owner;

	private protected bool IsOwnedBy( Doom3Actor actor ) => owner is not null && Doom3EntityEvents.ObjectOf( owner ) == actor.GameObject;

	protected virtual void SetTouchable( bool touchable ) => Touchable = touchable;
}

/// <summary>
/// <c>trigger_multiple</c>, <c>trigger_once</c>, <c>trigger_relay</c> (idTrigger_Multi) and <c>trigger_entityname</c>
/// (idTrigger_EntityName, when <see cref="EntityNameFilter"/> is set). Base gamex86.dll:
/// <list type="bullet">
/// <item>Touch (Multi 0x1009dd60): nothing while it waits to be triggered first, if the toucher isn't allowed
/// (<see cref="TouchClient"/> for players, <see cref="TouchOther"/> for anything else), before its next trigger time,
/// without the item it <see cref="Requires"/>, or if it faces the wrong way (<see cref="Facing"/>). <c>toggleTriggerFirst</c> makes it wait to be triggered again.
/// EntityName (0x1009e400): only what has its <c>entityname</c> (case sensitive).</item>
/// <item>Activate (Multi 0x1009dc30, EntityName 0x1009e2f0): nothing before its next trigger time (or, for
/// EntityName, from anything not named so), nor without the item it requires; if it waits to be triggered first, that's all it does.</item>
/// <item>Either way its next trigger time becomes a millisecond on; with a <c>delay</c> it's pushed by
/// delay + random_delay·crandom and the action is posted for <c>delay</c> seconds (random_delay isn't in that), else it
/// happens at once.</item>
/// <item>The action (TriggerAction 0x1009db50 / 0x1009e220) activates its targets (with itself as the activator if
/// <c>triggerWithSelf</c>), then starts its <c>call</c> function, then sets the next trigger time wait + random·crandom
/// on, or with a negative wait removes the trigger (posted for 0 ms).</item>
/// </list>
/// The items are the session's (<see cref="Doom3Progression.RequirementMet"/>), whoever found them. Touch is by players,
/// and by <see cref="Doom3Activator"/>s and monsters that move as "other". A <c>flashlight_trigger</c> is touched by the
/// beams of Doom 3's flashlights and by nothing else (<see cref="Doom3Actors"/>). In
/// multiplayer every player touches the host's copy, which alone goes off; what it does reaches clients through
/// <see cref="Doom3EntitySync"/>.
/// </summary>
[Title( "Doom 3 Trigger" ), Category( "Doom 3" ), Icon( "sensors" )]
public sealed class Doom3Trigger : Doom3TriggerBase, Component.ITriggerListener, IDoom3Activatable, IDoom3TouchedByActors
{
	/// <summary>Seconds between firings, or negative to fire once and be removed.</summary>
	[Property] public float Wait { get; set; } = 0.5f;
	[Property] public float Random { get; set; }

	/// <summary>Seconds from being triggered to firing.</summary>
	[Property] public float Delay { get; set; }
	[Property] public float RandomDelay { get; set; }

	/// <summary>Whether players touching it set it off (Spawn 0x1009f090: on unless <c>noTouch</c> or <c>noClient</c>).</summary>
	[Property] public bool TouchClient { get; set; } = true;

	/// <summary>Whether anything else touching it sets it off (<c>anyTouch</c> or <c>noClient</c>).</summary>
	[Property] public bool TouchOther { get; set; }

	/// <summary>Whether it's a <c>flashlight_trigger</c>, which only a flashlight's beam touches (its contents are 0x8000 rather than a trigger's 0x1000).</summary>
	[Property] public bool TouchFlashlight { get; set; }

	/// <summary>Has to be activated once before it does anything.</summary>
	[Property] public bool TriggerFirst { get; set; }
	[Property] public bool ToggleTriggerFirst { get; set; }
	[Property] public bool TriggerWithSelf { get; set; }

	/// <summary>
	/// Players only set it off looking within <see cref="AngleLimit"/> degrees of its forward (<c>facing</c>,
	/// 0x1009da20: the angle between its axis and the player's view, against <c>angleLimit</c>, default 30).
	/// </summary>
	[Property] public bool Facing { get; set; }
	[Property] public float AngleLimit { get; set; } = 30;

	/// <summary>
	/// The item a player has to carry to set it off (<c>requires</c>, its <c>inv_name</c>), which is used up with
	/// <c>removeItem</c>. Not a trigger_entityname's.
	/// </summary>
	[Property] public string Requires { get; set; }
	[Property] public bool RemoveItem { get; set; }

	/// <summary>For a trigger_entityname: the name of what sets it off. Null for the others.</summary>
	[Property] public string EntityNameFilter { get; set; }

	bool waitingForFirst, started;
	int nextTriggerTime;
	readonly Doom3TouchingPlayers touching = new();

	bool IsEntityName => EntityNameFilter is not null;

	protected override void OnStart() => Init();

	void Init()
	{
		if ( started )
			return;
		started = true;
		waitingForFirst = TriggerFirst;
	}

	private protected override void KeepState( Doom3StateFields state )
	{
		Init();
		base.KeepState( state );
		waitingForFirst = state.Value( "waitingForFirst", waitingForFirst );
		nextTriggerTime = state.Value( "nextTriggerTime", nextTriggerTime );
	}

	void ITriggerListener.OnTriggerEnter( GameObject other ) => touching.Enter( other );

	void ITriggerListener.OnTriggerExit( GameObject other ) => touching.Exit( other );

	protected override void OnEnabled() => Doom3Actors.Get( Scene )?.Add( this );

	protected override void OnDisabled() => Doom3Actors.Get( Scene )?.Remove( this );

	void IDoom3TouchedByActors.TouchedBy( Doom3Actor actor )
	{
		if ( !Touchable || TouchFlashlight || !GoesOff )
			return;
		Doom3Signal.Raise( Entity, Doom3Signal.Touch );
		Touch( actor.GameObject, false );
	}

	/// <summary>A player's flashlight is on it (0x100a4dc0), in a game frame of the host.</summary>
	internal void FlashedBy( GameObject player )
	{
		if ( !Touchable || !GoesOff )
			return;
		Doom3Signal.Raise( Entity, Doom3Signal.Touch );
		Touch( player, true );
	}

	protected override void OnFixedUpdate()
	{
		// Only the host's triggers go off; what they do reaches clients from there. The game touches it for every entity
		// in it each frame; all but the first are then before its next trigger time.
		if ( !Touchable || TouchFlashlight || touching.IsEmpty || !GoesOff )
			return;
		// From a copy, as a touch can change the set (a player leaving through a teleport).
		foreach ( var player in touching.Now() )
		{
			// idEntity::TouchTriggers raises SIG_TOUCH on each trigger it's in (0x1001f323), before the touch is handled.
			Doom3Signal.Raise( Components.Get<Doom3Entity>(), Doom3Signal.Touch );
			Touch( player.GameObject, true );
		}
	}

	/// <summary>Something touched it: a player, or (<paramref name="isPlayer"/> false) anything else.</summary>
	public void Touch( GameObject other, bool isPlayer )
	{
		Init();
		if ( !Touchable || !Doom3EntitySync.IsAuthority || waitingForFirst || nextTriggerTime > Now )
			return;
		if ( IsEntityName )
		{
			if ( !other.IsValid() || NameOf( other ) != EntityNameFilter )
				return;
		}
		else
		{
			if ( isPlayer ? !TouchClient : !TouchOther )
				return;
			if ( !HasRequired( other ) || !IsFacing( other ) )
				return;
			if ( ToggleTriggerFirst )
				waitingForFirst = true;
		}
		Trigger( other );
	}

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		Init();
		if ( nextTriggerTime > Now )
			return;
		if ( IsEntityName )
		{
			if ( !activator.IsValid() || NameOf( activator ) != EntityNameFilter )
				return;
		}
		else if ( !HasRequired( activator ) || !IsFacing( activator ) )
			return;
		if ( waitingForFirst )
		{
			waitingForFirst = false;
			return;
		}
		Trigger( activator );
	}

	/// <summary>Whether the item it requires is there, which uses it up with <see cref="RemoveItem"/> (0x1009dc5f, 0x1009ddef).</summary>
	bool HasRequired( GameObject activator ) =>
		string.IsNullOrEmpty( Requires ) || Doom3Progression.Get( Scene )?.RequirementMet( activator, Requires, RemoveItem ) != false;

	bool IsFacing( GameObject activator )
	{
		if ( !Facing || activator?.Components.GetInAncestorsOrSelf<PlayerController>() is not { } player )
			return true;
		float dot = Vector3.Dot( WorldRotation.Forward, player.EyeAngles.Forward );
		float angle = dot <= -1 ? 180 : dot >= 1 ? 0 : MathF.Acos( dot ) * 180 / MathF.PI;
		return angle <= AngleLimit;
	}

	void Trigger( GameObject activator )
	{
		nextTriggerTime = Now + 1;
		if ( Delay > 0 )
		{
			nextTriggerTime += Milliseconds( Delay + RandomDelay * CRandom() );
			Scripts?.Post( this, Delay, Doom3PostedEvents.TriggerAction, activator );
		}
		else
			TriggerAction( activator );
	}

	internal void TriggerAction( GameObject activator )
	{
		var entity = Entity;
		if ( entity is null )
			return;
		entity.ActivateTargets( TriggerWithSelf && !IsEntityName ? GameObject : activator );
		entity.CallScript();
		if ( Wait >= 0 )
			nextTriggerTime = Now + Milliseconds( Wait + Random * CRandom() );
		else
		{
			nextTriggerTime = Now + 1;
			Scripts?.Post( entity, 0, Doom3PostedEvents.ImmediateRemove );
		}
	}
}

/// <summary>
/// <c>trigger_count</c> (idTrigger_Count, base gamex86.dll): each activation (0x1009e900) counts, and at its
/// <c>count</c> (Spawn 0x1009cc20, default 1) it posts its action for <c>delay</c> seconds (0 too) and starts counting
/// again if <c>repeat</c>, else stops counting. The action (0x1009cc70) activates its targets, starts its <c>call</c>
/// function, and removes the trigger once it's stopped counting. Only the host counts.
/// </summary>
[Title( "Doom 3 Count Trigger" ), Category( "Doom 3" ), Icon( "pin" )]
public sealed class Doom3CountTrigger : Doom3TriggerBase, IDoom3Activatable
{
	[Property] public int Count { get; set; } = 1;
	[Property] public bool Repeat { get; set; }
	[Property] public float Delay { get; set; }

	int count;
	bool spent;

	private protected override void KeepState( Doom3StateFields state )
	{
		base.KeepState( state );
		count = state.Value( "count", count );
		spent = state.Value( "spent", spent );
	}

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || spent || Count < 0 || ++count < Count )
			return;
		if ( Repeat )
			count = 0;
		else
			spent = true;
		Scripts?.Post( this, Delay, Doom3PostedEvents.TriggerAction, activator );
	}

	internal void TriggerAction( GameObject activator )
	{
		if ( Entity is not { } entity )
			return;
		entity.Fire( activator );
		if ( spent )
			entity.Remove();
	}
}

/// <summary>
/// <c>trigger_timer</c> (idTrigger_Timer, base gamex86.dll): while it's on it activates its targets, with itself as the
/// activator and without its <c>call</c> function (0x1009e740), every <c>wait</c> + <c>random</c>·crandom seconds (both
/// default 1; random is cut to wait - 0.001 if it's not less, Spawn 0x1009e600), or once with a negative wait.
/// <c>start_on</c> starts it, the first time after <c>delay</c> seconds. Activating it (0x1009e7b0) turns it off if it's
/// on and the activator is named its <c>offName</c> (any activator without one), else on, after <c>delay</c> again, if
/// the activator is named its <c>onName</c> (names compared ignoring case). Runs on the host; what it activates reaches
/// clients through <see cref="Doom3EntitySync"/>.
/// </summary>
[Title( "Doom 3 Timer Trigger" ), Category( "Doom 3" ), Icon( "timer" )]
public sealed class Doom3TimerTrigger : Doom3TriggerBase, IDoom3Activatable
{
	[Property] public float Wait { get; set; } = 1;
	[Property] public float Random { get; set; } = 1;
	[Property] public float Delay { get; set; }
	[Property] public bool StartOn { get; set; }
	[Property] public string OnName { get; set; }
	[Property] public string OffName { get; set; }

	bool on, started;

	protected override void OnStart()
	{
		if ( started || !Doom3EntitySync.IsAuthority )
			return;
		started = true;
		on = StartOn;
		if ( on )
			Scripts?.Post( this, Delay, Doom3PostedEvents.Timer );
	}

	private protected override void KeepState( Doom3StateFields state )
	{
		// What that posts is replaced by the save's events.
		OnStart();
		base.KeepState( state );
		on = state.Value( "on", on );
	}

	internal void Timer()
	{
		Entity?.ActivateTargets( GameObject );
		if ( Wait >= 0 )
			Scripts?.Post( this, Wait + Random * CRandom(), Doom3PostedEvents.Timer );
	}

	static bool Named( GameObject activator, string name ) =>
		string.IsNullOrEmpty( name ) || string.Equals( NameOf( activator ), name, StringComparison.OrdinalIgnoreCase );

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		OnStart();
		if ( on )
		{
			if ( !Named( activator, OffName ) )
				return;
			on = false;
			Scripts?.CancelPosted( this, Doom3PostedEvents.Timer );
		}
		else if ( Named( activator, OnName ) )
		{
			on = true;
			Scripts?.Post( this, Delay, Doom3PostedEvents.Timer );
		}
	}
}

/// <summary>
/// <c>trigger_touch</c> (idTrigger_Touch, base gamex86.dll): while it's on (<c>start_on</c>, Spawn 0x1009ed50), every
/// frame (Think 0x1009ef60 → 0x1009ee20) each entity in its box has the trigger's targets activated with it as the
/// activator and gets a new thread of the <c>call</c> function on itself (see <see cref="Run"/>), DelayedStart( 0 ); without
/// a call function it does nothing. Activating it turns it on or off (0x1009ce00), <c>enable</c> on and <c>disable</c> off
/// (0x1009ce20 / 0x1009ce30). The mount counts players (with no self: they aren't script entities) and map entities whose
/// colliders are in its box. Runs on the host, at the fixed-update rate rather than the game's 60 frames a second (a
/// difference: with a slower fixed rate its function runs fewer times a second).
/// </summary>
[Title( "Doom 3 Touch Trigger" ), Category( "Doom 3" ), Icon( "touch_app" )]
public sealed class Doom3TouchTrigger : Doom3TriggerBase, IDoom3Activatable
{
	[Property] public bool On { get; set; }

	/// <summary>Its box, in its own space.</summary>
	[Property] public BBox Box { get; set; }

	/// <summary>What touched it this tick, each set off once; kept, not made each tick.</summary>
	readonly HashSet<GameObject> seen = [];

	public void Activate( GameObject activator ) => On = !On;

	protected override void SetTouchable( bool touchable ) => On = touchable;

	private protected override void KeepState( Doom3StateFields state )
	{
		base.KeepState( state );
		On = state.Value( "on", On );
	}

	protected override void OnFixedUpdate()
	{
		if ( !On || !GoesOff || Entity is not { } entity || entity.Key( "call" ) is not { Length: > 0 } function )
			return;
		var box = Box.Transform( WorldTransform );
		var seen = this.seen;
		seen.Clear();
		foreach ( var found in Scene.FindInPhysics( box ) )
		{
			var player = found.Components.GetInAncestorsOrSelf<PlayerController>();
			if ( player is not null && Doom3LevelChange.IsComing( player ) )
				continue;
			GameObject other = player?.GameObject;
			Doom3Entity otherEntity = null;
			if ( other is null )
			{
				otherEntity = found.Components.GetInAncestorsOrSelf<Doom3Entity>();
				if ( otherEntity is null || otherEntity == entity || otherEntity.IsWorld )
					continue;
				other = otherEntity.GameObject;
			}
			if ( !seen.Add( other ) )
				continue;
			entity.ActivateTargets( other );
			// A player is passed as their script entity (Doom3PlayerScript): alphalabs3's crane checks its spawnclass.
			Run( entity, function, otherEntity is not null ? otherEntity.Script : Scripts?.Players.EntityOf( other ) );
		}
		seen.Clear();
	}

	/// <summary>
	/// Starts the call function for what touched it. The game's CallFunction( other, function ) puts the toucher where a
	/// method's self goes, which for a plain function is its first parameter: alphalabs3's <c>kill_lastobject( entity
	/// lastobject )</c> is called so, and guards against the toucher being the player.
	/// </summary>
	void Run( Doom3Entity entity, string function, Scripting.ScriptEntity toucher )
	{
		if ( Scripts?.RuntimeFor( entity ) is not { } runtime || runtime.Program.FindFunction( function.Trim() ) is not { } target )
			return;
		var owner = Scripts.WorldOf( GameObject );
		var thread = target.Object is null && target.Parameters.Length > 0 && target.Parameters[0].HoldsEntity
			? runtime.Start( target, null, [Scripting.ScriptValue.FromEntity( toucher )], null, owner )
			: runtime.Start( target, toucher, default, null, owner );
		thread.Cause = $"{entity.EntityName} call";
	}
}

/// <summary>
/// <c>trigger_hurt</c> (idTrigger_Hurt). Base gamex86.dll:
/// <list type="bullet">
/// <item>Spawn (0x1009cd30): <c>on</c> (GetBool, "1"), <c>delay</c> (GetFloat, "1.0"), its next hurt time is now.</item>
/// <item>Activate (0x1009cd80) turns it on or off; <c>enable</c> / <c>disable</c> are idTrigger's, as for any trigger.</item>
/// <item>Touch (0x1009ea50): when it's on and the game time has reached its next hurt time, the toucher's Damage with no
/// inflictor or attacker (the world: so skill doesn't count, see <see cref="Doom3Vitals"/>), no direction, its
/// <c>def_damage</c> (default <c>damage_painTrigger</c>; a map's <c>damage</c> key isn't read) at scale 1; then it activates
/// its targets with the toucher, starts its <c>call</c> function, and its next hurt time is <c>delay</c> on (fistp:
/// rounded). Save/restore (0x1009ccf0) keeps on, delay and the next hurt time.</item>
/// <item>Resurrection of Evil (Touch 0x100b3bd0) adds <c>playerOnly</c> and <c>kick_from_center</c> (the direction is
/// from the trigger's origin to the toucher's, which with the damageDef's knockback pushes the player out).</item>
/// </list>
/// The game hurts whatever touches it: players, monsters and func_activator (see <see cref="Victim"/>); in the mount also
/// s&amp;box's NPCs, as its monsters, but not props or other things with health. It has one next hurt
/// time, so in a frame only the first toucher is hurt: the game's single player is hurt every <c>delay</c>. With several
/// touchers the mount hurts every one in it on the frame it goes off, so that each is hurt at the single
/// player's rate rather than taking turns (a choice: the game's multiplayer maps have no trigger_hurt in reach of two
/// players to compare with). It runs on the host's game frames (with the movers), so it goes off on the game's frame
/// times: dhewm3, standing in comm1's trigger_hurt_7, a hit every 60 tics. Touching raises SIG_TOUCH each frame, before
/// the touch is handled (idEntity::TouchTriggers, 0x1001f323).
/// </summary>
[Title( "Doom 3 Hurt Trigger" ), Category( "Doom 3" ), Icon( "healing" )]
public sealed class Doom3HurtTrigger : Doom3TriggerBase, Component.ITriggerListener, IDoom3Activatable, IDoom3Physics, IDoom3TouchedByActors
{
	[Property] public bool On { get; set; } = true;
	[Property] public float Delay { get; set; } = 1;
	[Property] public string DamageDef { get; set; } = "damage_painTrigger";

	/// <summary>Resurrection of Evil's <c>playerOnly</c>: only players are hurt (see <see cref="Victim"/> for the rest).</summary>
	[Property] public bool PlayerOnly { get; set; }

	/// <summary>Resurrection of Evil's <c>kick_from_center</c>.</summary>
	[Property] public bool KickFromCenter { get; set; }

	static readonly Sandbox.Diagnostics.ProfileScope Scope = new( "Doom3HurtTrigger.Touch" );

	/// <summary>The game time it may next hurt, in milliseconds; 0 (the map's start) until it first has.</summary>
	int nextTime;

	readonly Doom3TouchingPlayers touching = new();

	readonly List<PlayerController> hurt = [];

	/// <summary>The engine's NPCs in it (see <see cref="Victim"/>), by the object that came in.</summary>
	readonly Dictionary<GameObject, Sandbox.Npcs.BaseNpc> others = [];

	readonly List<Sandbox.Npcs.BaseNpc> hurtOthers = [];

	protected override void OnEnabled()
	{
		Scripts?.AddPhysics( this );
		Doom3Actors.Get( Scene )?.Add( this );
	}

	protected override void OnDisabled()
	{
		Scripts?.RemovePhysics( this );
		Doom3Actors.Get( Scene )?.Remove( this );
	}

	bool IDoom3Physics.RunsEverywhere => false;

	(Vector3 Position, Rotation Rotation)? IDoom3Physics.LocalAt( float time ) => null;

	public void Activate( GameObject activator )
	{
		if ( Doom3EntitySync.IsAuthority )
			On = !On;
	}

	private protected override void KeepState( Doom3StateFields state )
	{
		base.KeepState( state );
		On = state.Value( "on", On );
		nextTime = state.Value( "nextTime", nextTime );
	}

	void ITriggerListener.OnTriggerEnter( GameObject other )
	{
		if ( touching.Enter( other ) || Doom3Entity.PlayerOf( other ) is not null || !Doom3EntitySync.IsAuthority )
			return;
		if ( Victim( other ) is { } npc )
			others[other] = npc;
	}

	void ITriggerListener.OnTriggerExit( GameObject other )
	{
		touching.Exit( other );
		others.Remove( other );
	}

	/// <summary>
	/// What else than a player a hurt trigger hurts for being in its box. In the game only what calls TouchTriggers
	/// (base 0x1001f1e0) touches triggers: players (think, 0x10083c49), monsters (idAI's movement, 0x100baf39, 0x100bb761,
	/// 0x100bbccc) and func_activator (0x1004fda3); moveables and ragdolls never do. The mount's monsters touch it
	/// themselves (<see cref="IDoom3TouchedByActors"/>). Of what isn't the map's, only s&amp;box's NPCs
	/// (<see cref="Sandbox.Npcs.BaseNpc"/>, which Sandbox's scientist, combat and driver NPCs derive from) are hurt, as the
	/// game's monsters would be: props with health and other damageables aren't.
	/// </summary>
	static Sandbox.Npcs.BaseNpc Victim( GameObject other ) =>
		other.Components.Get<Sandbox.Npcs.BaseNpc>( FindMode.EnabledInSelf | FindMode.InAncestors ) is { } npc and not Doom3Monster ? npc : null;

	/// <summary>
	/// A monster has moved in it. This is in the monster's own frame, at whose end its script's <c>AI_PAIN</c> is cleared: so
	/// it cries out but never flinches (dhewm3: an imp hit by alphalabs1's trigger_hurt_1 runs on).
	/// </summary>
	void IDoom3TouchedByActors.TouchedBy( Doom3Actor actor )
	{
		if ( !Touchable || PlayerOnly || !GoesOff || IsOwnedBy( actor ) )
			return;
		Doom3Signal.Raise( Entity, Doom3Signal.Touch );
		if ( !On || Now < nextTime || Entity?.Game is not { } game )
			return;
		HurtOther( actor.Components.Get<Doom3Monster>(), Formats.WeaponDecls.ReadDamage( game.Decls, DamageDef ) );
		nextTime = Now + Milliseconds( Delay );
	}

	/// <summary>
	/// As the game's idEntity::Damage takes it: the def's damage, no skill, armour or protection (those are idPlayer's: the
	/// skill scales at 0x101BB08C..94 are only read in its damage points, 0x10074c15..3f). Then what it sets off.
	/// </summary>
	void HurtOther( Sandbox.Npcs.BaseNpc npc, Formats.DamageDescription damage )
	{
		if ( !npc.IsValid() )
			return;
		if ( damage is not null && Doom3Vitals.Amount( npc.GameObject, damage, 1, true, false ) is > 0 and var amount )
		{
			var info = new DamageInfo( amount, null, null ) { Origin = WorldPosition, Position = npc.WorldPosition };
			info.Tags.Add( "doom3_trigger_hurt" );
			((IDamageable)npc).OnDamage( info );
		}
		if ( Entity is { } entity && npc.IsValid() )
		{
			entity.ActivateTargets( npc.GameObject );
			entity.CallScript();
		}
	}

	/// <summary>A game frame on the host: what's in it touches it.</summary>
	void IDoom3Physics.RunPhysics( int time )
	{
		if ( !Touchable || (touching.IsEmpty && others.Count == 0) || !GoesOff )
			return;
		using var _ = Scope.Start();
		hurt.Clear();
		hurt.AddRange( touching.Now() );
		hurtOthers.Clear();
		if ( !PlayerOnly && others.Count > 0 )
		{
			foreach ( var (go, npc) in others )
			{
				// Removing while going through is allowed for a Dictionary.
				if ( !go.IsValid() || npc is not { IsValid: true, Active: true } )
					others.Remove( go );
				else if ( !hurtOthers.Contains( npc ) )
					hurtOthers.Add( npc );
			}
		}
		if ( hurt.Count == 0 && hurtOthers.Count == 0 )
			return;
		var damage = On && time >= nextTime && Entity?.Game is { } game ? Formats.WeaponDecls.ReadDamage( game.Decls, DamageDef ) : null;
		bool goesOff = On && time >= nextTime;
		foreach ( var player in hurt )
		{
			if ( !player.IsValid() )
				continue;
			Doom3Signal.Raise( Entity, Doom3Signal.Touch );
			if ( !goesOff )
				continue;
			if ( damage is not null )
				Hurt( player, damage );
			if ( Entity is { } entity )
			{
				entity.ActivateTargets( player.GameObject );
				entity.CallScript();
			}
		}
		hurt.Clear();
		foreach ( var npc in hurtOthers )
		{
			Doom3Signal.Raise( Entity, Doom3Signal.Touch );
			if ( goesOff )
				HurtOther( npc, damage );
		}
		hurtOthers.Clear();
		if ( goesOff )
			nextTime = time + Milliseconds( Delay );
	}

	void Hurt( PlayerController player, Formats.DamageDescription damage )
	{
		var direction = KickFromCenter ? (player.WorldPosition - WorldPosition).Normal : Vector3.Zero;
		Doom3Projectile.Knockback( player, direction, damage, false );
		float amount = Doom3Vitals.Amount( player.GameObject, damage, 1, true, false );
		if ( amount <= 0 || player.GameObject.Components.Get<IDamageable>( FindMode.EverythingInSelfAndDescendants ) is not { } damageable )
			return;
		var info = new DamageInfo( amount, null, null ) { Origin = WorldPosition, Position = player.WorldPosition };
		info.Tags.Add( "doom3_trigger_hurt" );
		damageable.OnDamage( info );
	}
}

/// <summary>
/// A trigger class whose effect the mount doesn't have yet (<c>trigger_fade</c>, idTrigger_Fade: a player effect for a
/// later phase). It's a named entity that scripts can find, enable and disable, and activating it says once per class that
/// nothing is seen of it.
/// <para>
/// A fade activates its targets once it's done, <c>fadeTime</c> seconds on (base 0x1009ebd0, d3xp 0x100b3e50), and that
/// part is done here: hellhole's ending starts with a fade, whose targets are the rest of it.
/// </para>
/// </summary>
[Title( "Doom 3 Unfinished Trigger" ), Category( "Doom 3" ), Icon( "sensors_off" )]
public sealed class Doom3UnfinishedTrigger : Doom3TriggerBase, IDoom3Activatable
{
	[Property] public string ClassName { get; set; }

	static readonly HashSet<string> reported = new( StringComparer.Ordinal );

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		if ( reported.Add( ClassName ?? "" ) )
			Log.Info( $"Doom 3: {ClassName} has no effect on players yet when activated" );
		if ( ClassName == "idTrigger_Fade" && Entity is { } entity )
			Scripts?.Post( entity, Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "fadeTime" ) ?? "0.5", false ), Doom3PostedEvents.ActivateTargets, activator );
	}
}

/// <summary>
/// <c>func_rotating</c> (idRotater): turns at <see cref="Speed"/> degrees a second about one axis, its angles
/// added to where it was placed (from <c>gamex86.dll</c>: <c>x_axis</c> turns roll, <c>y_axis</c> pitch,
/// otherwise yaw). Activating it starts or stops it.
/// <para>
/// In multiplayer every machine turns its own copy while it's on, so that it turns smoothly everywhere. How far it has
/// turned is worked out from <see cref="Doom3ScriptSystem"/>'s frame count, which clients keep to the host's, so the
/// copies agree without being sent again. Only the host is activated; it sends whether it's on and how far it had turned
/// by which frame through <see cref="Doom3EntitySync"/>, and clients take those.
/// </para>
/// </summary>
[Title( "Doom 3 Rotating" ), Category( "Doom 3" ), Icon( "autorenew" )]
public sealed class Doom3Rotating : Component, IDoom3Activatable, IDoom3Saved
{
	string IDoom3Saved.StateName => "rotating";

	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		OnStart();
		var angles = state.Value( "placed", new Vector3( placed.pitch, placed.yaw, placed.roll ) );
		placed = new Angles( angles.x, angles.y, angles.z );
		on = state.Value( "on", on );
		turned = state.Value( "turned", turned );
		turnedAt = state.Value( "turnedAt", turnedAt );
	}

	/// <summary>Degrees a second about pitch, yaw and roll.</summary>
	[Property] public Angles Speed { get; set; } = new( 0, 100, 0 );
	[Property] public bool StartOn { get; set; } = true;

	Angles placed;
	float turned;
	long turnedAt;
	bool on, started;

	/// <summary>Whether it's turning, and for how many seconds it had turned by game frame <c>Frame</c>.</summary>
	internal (bool On, float Turned, long Frame) State
	{
		get
		{
			OnStart();
			return (on, turned, turnedAt);
		}
	}

	long Frame => Doom3ScriptSystem.Get( Scene )?.Frame ?? 0;

	/// <summary>Seconds it has turned by a frame.</summary>
	float TurnedBy( long frame ) => on ? turned + (float)((frame - turnedAt) * Doom3ScriptSystem.FrameTime) : turned;

	protected override void OnStart()
	{
		if ( started )
			return;
		started = true;
		// In what it's bound to, if anything, so that it's carried along with that.
		placed = LocalRotation.Angles();
		on = StartOn;
		turnedAt = Frame;
	}

	protected override void OnEnabled() => Doom3ScriptSystem.Get( Scene )?.AddRotater( this );

	protected override void OnDisabled() => Doom3ScriptSystem.Get( Scene )?.RemoveRotater( this );

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		OnStart();
		long now = Frame;
		turned = TurnedBy( now );
		turnedAt = now;
		on = !on;
		Doom3EntitySync.Get( Scene )?.RotaterChanged( this );
	}

	/// <summary>Takes the host's state, on a client.</summary>
	internal void SetState( bool turning, float seconds, long frame )
	{
		OnStart();
		on = turning;
		turned = seconds;
		turnedAt = frame;
		LocalRotation = Rotation.From( placed + Speed * TurnedBy( Frame ) );
	}

	/// <summary>Turns it to where it is at a game frame, while it's on.</summary>
	internal void RunFrame( long frame )
	{
		OnStart();
		if ( !on )
			return;
		LocalRotation = Rotation.From( placed + Speed * TurnedBy( frame ) );
	}
}

/// <summary>
/// The players in a trigger, kept by the game object that came in. The engine's enter and exit for a game object come with
/// its first collider in and its last out; its per-collider ones don't, and a PlayerController has two colliders (body
/// capsule and feet box). Going by those, a player whose capsule left while their feet stayed in would be dropped and not
/// come back until they walked out and in again. A player is in it while any object of theirs is.
/// </summary>
sealed class Doom3TouchingPlayers
{
	readonly Dictionary<GameObject, PlayerController> objects = [];
	readonly List<PlayerController> now = [];

	public bool IsEmpty => objects.Count == 0;

	/// <summary>A game object came in. Gives whether that brought a player in who wasn't already.</summary>
	public bool Enter( GameObject other )
	{
		if ( Doom3Entity.PlayerOf( other ) is not { } player )
			return false;
		bool isNew = !objects.ContainsValue( player );
		objects[other] = player;
		return isNew;
	}

	public void Exit( GameObject other ) => objects.Remove( other );

	/// <summary>
	/// The players in it, each once, after dropping objects and players that are gone, and without those who haven't arrived
	/// in the map yet (<see cref="Doom3LevelChange.IsComing"/>). A list kept on it, valid until the
	/// next call, so that a touch can change the set while it's gone through.
	/// </summary>
	public List<PlayerController> Now()
	{
		now.Clear();
		foreach ( var (go, player) in objects )
		{
			if ( !go.IsValid() || !player.IsValid() )
			{
				// Removing while going through is allowed for a Dictionary.
				objects.Remove( go );
				continue;
			}
			if ( !now.Contains( player ) && !Doom3LevelChange.IsComing( player ) )
				now.Add( player );
		}
		return now;
	}
}
