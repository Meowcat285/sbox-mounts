namespace IdTech4;

/// <summary>
/// <c>trigger_multiple</c>, <c>trigger_once</c> and <c>trigger_relay</c> (idTrigger_Multi): activates its targets
/// when a player touches it or something activates it, then waits before it can again (forever if wait is -1).
/// What the keys do is from the game's <c>def/triggers.def</c>, not disassembled. Required items aren't done. In
/// multiplayer it only goes off on the host; clients' copies do nothing.
/// </summary>
[Title( "Doom 3 Trigger" ), Category( "Doom 3" ), Icon( "sensors" )]
public sealed class Doom3Trigger : Component, Component.ITriggerListener, IDoom3Activatable
{
	/// <summary>Seconds between firings, or -1 for once.</summary>
	[Property] public float Wait { get; set; } = 0.5f;
	[Property] public float Random { get; set; }

	/// <summary>Seconds from being triggered to firing.</summary>
	[Property] public float Delay { get; set; }
	[Property] public float RandomDelay { get; set; }

	/// <summary>Only fires when activated (relays, and <c>noTouch</c> or <c>noClient</c> triggers).</summary>
	[Property] public bool NoTouch { get; set; }

	/// <summary>Has to be activated once before it does anything.</summary>
	[Property] public bool TriggerFirst { get; set; }

	TimeUntil ready;
	bool spent, waitingForFirst, started;
	readonly HashSet<PlayerController> touching = [];

	protected override void OnStart()
	{
		started = true;
		waitingForFirst = TriggerFirst;
	}

	void ITriggerListener.OnTriggerEnter( Collider other )
	{
		if ( Doom3Entity.PlayerOf( other ) is { } player )
			touching.Add( player );
	}

	void ITriggerListener.OnTriggerExit( Collider other )
	{
		if ( Doom3Entity.PlayerOf( other ) is { } player )
			touching.Remove( player );
	}

	protected override void OnFixedUpdate()
	{
		touching.RemoveWhere( x => !x.IsValid() );
		// Only the host's triggers go off; what they do reaches clients from there.
		if ( NoTouch || waitingForFirst || !Doom3EntitySync.IsAuthority )
			return;
		if ( touching.FirstOrDefault() is { } player )
			Fire( player.GameObject );
	}

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		if ( !started )
			OnStart();
		if ( waitingForFirst )
		{
			waitingForFirst = false;
			return;
		}
		Fire( activator );
	}

	void Fire( GameObject activator )
	{
		if ( spent || !ready )
			return;
		if ( Wait >= 0 )
			ready = MathF.Max( 0, Wait + Random * (Game.Random.Float() * 2 - 1) );
		else
			spent = true;

		float delay = MathF.Max( 0, Delay + RandomDelay * (Game.Random.Float() * 2 - 1) );
		var entity = Components.Get<Doom3Entity>();
		if ( entity is null )
			return;
		if ( delay <= 0 )
			entity.Fire( activator );
		else
			_ = FireLater( entity, activator, delay );
	}

	async Task FireLater( Doom3Entity entity, GameObject activator, float delay )
	{
		await Task.DelaySeconds( delay );
		if ( entity.IsValid() )
			entity.Fire( activator );
	}
}

/// <summary>
/// <c>trigger_count</c> (idTrigger_Count): fires its targets once it's been activated <see cref="Count"/> times,
/// then again each time as many more if it repeats. From <c>def/triggers.def</c>. Only the host counts.
/// </summary>
[Title( "Doom 3 Count Trigger" ), Category( "Doom 3" ), Icon( "pin" )]
public sealed class Doom3CountTrigger : Component, IDoom3Activatable
{
	[Property] public int Count { get; set; } = 1;
	[Property] public bool Repeat { get; set; }
	[Property] public float Delay { get; set; }

	int count;
	bool spent;

	public void Activate( GameObject activator )
	{
		// Only the host counts.
		if ( !Doom3EntitySync.IsAuthority || spent || ++count < Count )
			return;
		if ( Repeat )
			count = 0;
		else
			spent = true;
		var entity = Components.Get<Doom3Entity>();
		if ( entity is null )
			return;
		if ( Delay <= 0 )
			entity.Fire( activator );
		else
			_ = FireLater( entity, activator );
	}

	async Task FireLater( Doom3Entity entity, GameObject activator )
	{
		await Task.DelaySeconds( Delay );
		if ( entity.IsValid() )
			entity.Fire( activator );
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
public sealed class Doom3Rotating : Component, IDoom3Activatable
{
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
