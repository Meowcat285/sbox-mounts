using IdTech4.Actors;
using IdTech4.Scripting;
using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// A monster or character of a map (the game's idAI): its script object and that one's states, its animations, what being
/// activated, hurt and killed does to it, and its body afterwards. It thinks on the host, once in every game frame; the
/// other machines are sent what's on its animations' channels and pose it from the game's clock themselves.
/// </summary>
/// <remarks>
/// <para>From base gamex86.dll, each rule with its address where it's done here. dhewm3's traces of zombies and imps (idle,
/// hit, killed, triggered) gave the order within a frame: the script's thread, the torso's, the legs', then frame commands.</para>
/// <para>Whom it sees is in Doom3Actor.Senses.cs, where it goes in Doom3Actor.Move.cs, how it fights in Doom3Actor.Attack.cs,
/// what it looks at in Doom3Actor.Look.cs and how it's talked to in Doom3Actor.Talk.cs.</para>
/// </remarks>
[Title( "Doom 3 Actor" ), Category( "Doom 3" ), Icon( "accessibility_new" )]
public sealed partial class Doom3Actor : Component, IDoom3ScriptEvents, IDoom3Activatable, IDoom3Animated, IDoom3Saved
{
	/// <summary>The spawn classes that are actors with a mind of their own.</summary>
	internal static bool IsActorClass( string spawnClass ) => spawnClass is "idAI" or "idAI_Vagary";

	/// <summary>The tag of what's an actor's.</summary>
	internal const string Tag = "doom3_actor";

	static readonly ProfileScope ScopeThink = new( "Doom3Actor.Think" );
	static readonly ProfileScope ScopeScript = new( "Doom3Actor.Script" );
	static readonly ProfileScope ScopePose = new( "Doom3Actor.Pose" );

	/// <summary>How it moves (idAI's moveType, +0xF70).</summary>
	enum MoveType { Dead, Animation, Slide, Fly, Static }

	/// <summary>How its last move went (doom_defs.script's MOVE_STATUS_*, +0xF78).</summary>
	enum MoveStatus { Done, Moving, Waiting, DestinationNotFound, DestinationUnreachable, BlockedByWall, BlockedByObject, BlockedByEnemy, BlockedByMonster }

	/// <summary>What the model is of its body, and of a head that's a model of its own.</summary>
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public SkinnedModelRenderer HeadRenderer { get; set; }

	Doom3Entity entity;
	Doom3Entity Entity => entity.IsValid() ? entity : entity = Components.Get<Doom3Entity>( FindMode.EverythingInSelf );
	Doom3Monster monster;
	Doom3Monster Monster => monster.IsValid() ? monster : monster = Components.Get<Doom3Monster>( FindMode.EverythingInSelf );
	Doom3ScriptSystem Scripts => Doom3ScriptSystem.Get( Scene );

	string Key( string key ) => Entity is { } e ? Doom3EntityEvents.Value( e, key ) : null;
	int Whole( string key, int otherwise = 0 ) => Key( key ) is { } text ? (int)Doom3EntityEvents.LeadingNumber( text, true ) : otherwise;
	float Number( string key, float otherwise = 0 ) => Key( key ) is { } text ? Doom3EntityEvents.LeadingNumber( text, false ) : otherwise;

	// ---- On the host

	ActorScript script;
	readonly List<Formats.FrameCommand> commands = [];

	/// <summary>The fields of its script object that change every frame, by where they are in it; -1 for one that it hasn't got.</summary>
	int painField = -1, specialDamageField = -1, pushedField = -1, hitEnemyField = -1;
	int enemyVisibleField = -1, enemyInViewField = -1, moveDoneField = -1, onGroundField = -1, forwardField = -1, blockedField = -1, obstacleField = -1, unreachableField = -1;

	int lastThink = -1;
	bool stopped, allowsHiddenMovement, neverDormant;
	MoveType moveType = MoveType.Animation;
	ScriptEntity enemy;

	/// <summary>Which way it faces and is to face (degrees), how fast it's turning and how fast it may (<c>turn_rate</c>).</summary>
	float yaw, idealYaw, turnSpeed, turnRate = 360;

	int nextBlink, scenes, scene;

	int? team;

	/// <summary>The game's <c>team</c>, on every machine: 0 is the player's. Null for one that a client was sent and that doesn't have its keys yet.</summary>
	public int? Team => team ??= Entity?.Game is null ? null : Whole( "team" );

	/// <summary>Whom it fights, if anyone.</summary>
	internal ScriptEntity Enemy => enemy;

	/// <summary>Whether it's been killed.</summary>
	[Sync( SyncFlags.FromHost ), Change( nameof( ApplyLife ) )] public bool IsDead { get; private set; }

	/// <summary>Whether anyone would see it do anything: while not, it doesn't think (see <see cref="Doom3Actors"/>).</summary>
	[Sync( SyncFlags.FromHost )] public bool IsDormant { get; private set; }

	/// <summary>The scripts' state and those of its torso and legs, for traces.</summary>
	internal (string State, string Torso, string Legs) States =>
		script is null ? default : (script.State, script.Channels[ActorAnimator.Torso].State, script.Channels[ActorAnimator.Legs].State);

	/// <summary>What it says of itself for traces: the animations on its channels, where it faces, its health and enemy.</summary>
	internal (ActorAnimator Body, ActorAnimator Head, float Yaw, float IdealYaw, int Health, ScriptEntity Enemy, int MoveStatus, int MoveType) Traced =>
		(bodyAnimator, headAnimator, yaw, idealYaw, health, enemy, (int)move.Status, (int)moveType);

	void SetFlag( string name, bool value )
	{
		if ( script is { Started: true } )
			script.Entity.SetField( name, ScriptValue.FromBool( value ) );
	}

	void SetFlag( int field, bool value )
	{
		if ( field >= 0 && field < script.Entity.Fields.Length )
			script.Entity.Fields[field] = ScriptValue.FromBool( value );
	}

	bool GetFlag( string name ) => script is { Started: true } && script.Entity.GetField( name ).X != 0;

	protected override void OnEnabled() => Doom3Actors.Get( Scene )?.Add( this );

	protected override void OnDisabled() => Doom3Actors.Get( Scene )?.Remove( this );

	protected override void OnDestroy()
	{
		script?.Stop();
		EndAttack();
	}

	protected override void OnStart()
	{
		if ( Scene.IsEditor )
			return;
		SetUp();
		Scripts?.Animate( this );
	}

	/// <summary>What the host made of its keys, once, before anything else is done with it there (idActor's and idAI's Spawn, 0x100152a0 and 0x100bccf0).</summary>
	bool SetUpHost()
	{
		if ( script is not null )
			return true;
		if ( !Doom3EntitySync.IsAuthority || !SetUp() || Scripts is not { } system || system.RuntimeFor( Entity ) is not { } runtime )
			return false;
		var random = new Random();
		bodyAnimator = new ActorAnimator( bodyModel.Clips, random );
		if ( headModel is not null )
			headAnimator = new ActorAnimator( headModel.Clips, random );
		// The threads of one that no map made are its own, not the map's: it may be where there's none, and only a level change
		// takes it away with the map (Doom3LevelChange.Leaving).
		script = new ActorScript( runtime, Entity.Script, Doom3Spawner.IsOwn( Entity ) ? null : system.WorldOf( GameObject ), bodyAnimator, headAnimator,
			text => Log.Warning( $"Doom 3: {text}" ) );
		yaw = idealYaw = MathX.NormalizeDegrees( WorldRotation.Yaw() );
		turnRate = Number( "turn_rate", 360 );
		scenes = Whole( "num_cinematics" );
		neverDormant = Whole( "neverdormant" ) != 0;
		SetUpDamage();
		SetUpSenses();
		SetUpMove();
		SetUpAttack();
		SetUpSmoke();
		SetUpTalk();
		// num_cinematics, hide, teleport and trigger_anim have it wait to be triggered, unseen (0x100be076..0x100be162)
		if ( !IsDead )
		{
			if ( scenes > 0 || Entity.IsHidden || Whole( "teleport" ) != 0 || !string.IsNullOrEmpty( Key( "trigger_anim" ) ) )
				Hide();
			else
			{
				StartAmbientSound();
				SetChatter();
			}
		}
		return true;
	}

	/// <summary>
	/// Its script object's constructor runs when it first thinks, not when it spawns (0x1000f970; see
	/// <see cref="Doom3Entity.ConstructScriptObject"/> for the others).
	/// </summary>
	void Construct()
	{
		if ( ScriptObject is not { } type )
		{
			Log.Warning( $"Script object '{Key( "scriptobject" )}' not found on entity '{Entity.EntityName}'." );
			stopped = true;
			return;
		}
		script.Construct( type );
		FindFields();
		SetFlag( "AI_ONGROUND", onGround );
		SetFlag( "AI_MOVE_DONE", true );
	}

	ScriptObjectType ScriptObject => Key( "scriptobject" ) is { } name && !string.IsNullOrWhiteSpace( name ) ? Scripts.RuntimeFor( Entity ).Program.FindObject( name ) : null;

	/// <summary>Where its flags are in its script object, by the type: a save's state is read before the object is there again.</summary>
	void FindFields()
	{
		var type = ScriptObject;
		int At( string name ) => type?.FindField( name )?.Index ?? -1;
		painField = At( "AI_PAIN" );
		specialDamageField = At( "AI_SPECIAL_DAMAGE" );
		pushedField = At( "AI_PUSHED" );
		hitEnemyField = At( "AI_HIT_ENEMY" );
		enemyVisibleField = At( "AI_ENEMY_VISIBLE" );
		enemyInViewField = At( "AI_ENEMY_IN_FOV" );
		moveDoneField = At( "AI_MOVE_DONE" );
		onGroundField = At( "AI_ONGROUND" );
		forwardField = At( "AI_FORWARD" );
		blockedField = At( "AI_BLOCKED" );
		obstacleField = At( "AI_OBSTACLE_IN_PATH" );
		unreachableField = At( "AI_DEST_UNREACHABLE" );
	}

	/// <summary>One game frame on the host (idAI::Think, 0x100be230).</summary>
	/// <param name="now">The frame's game time, in milliseconds.</param>
	/// <param name="previous">The game time of the frame before.</param>
	/// <param name="system">Which knows who can be seen from where.</param>
	internal void Think( int now, int previous, Doom3Actors system )
	{
		if ( (stopped || isGrabbed) && moveType == MoveType.Dead || !SetUpHost() || Doom3Entity.IsGone( GameObject ) )
			return;
		using var profile = ScopeThink.Start();
		script.Now = now;
		if ( UpdateDormant( now, system ) )
			return;
		if ( stopped )
			return;
		lastThink = now;
		if ( enemy is not null && IsDeadEntity( enemy ) )
		{
			ClearEnemy();
			SetFlag( "AI_ENEMY_DEAD", true );
		}
		bool hidden = Entity.IsHidden;
		if ( scenes > 0 && !IsDead )
		{
			if ( !hidden && bodyAnimator.Channels[ActorAnimator.Torso].Newest is var playing && (playing.Clip == 0 || playing.End >= 0 && playing.End <= now) )
				PlayScene();
		}
		else
		{
			if ( !script.Started )
				Construct();
			if ( stopped )
				return;
			Listen( now );
			UpdateEnemy( now );
			using ( ScopeScript.Start() )
			{
				script.UpdateState();
				SetFlag( hitEnemyField, false );
				if ( script.Started && (!hidden || allowsHiddenMovement) )
					script.UpdateChannels();
			}
			if ( Doom3Entity.IsGone( GameObject ) )
				return;
			// Its script may have hidden or shown it.
			hidden = Entity.IsHidden;
			if ( moveType != MoveType.Dead )
			{
				if ( !hidden || allowsHiddenMovement )
					Move( now, previous );
				if ( Doom3Entity.IsGone( GameObject ) )
					return;
				if ( !hidden )
				{
					Chatter( now );
					Blink( now );
				}
			}
		}
		if ( !Entity.IsHidden || allowsHiddenMovement )
			RunCommands( previous, now );
		if ( script.Started )
		{
			SetFlag( painField, false );
			SetFlag( specialDamageField, false );
			SetFlag( pushedField, false );
			PublishLook();
		}
		Publish();
	}

	/// <summary>Whether it's dormant now (0x1001c520; see <see cref="Doom3Actors.IsDormant"/>), which the other machines are told.</summary>
	bool UpdateDormant( int now, Doom3Actors system )
	{
		bool dormant = !neverDormant && !IsDead && system.IsDormant( Area(), now, ref unseenSince, ref awakened );
		if ( dormant != IsDormant )
			IsDormant = dormant;
		return dormant;
	}

	/// <summary>The area of the map that it's in, looked up again once it has moved.</summary>
	int Area()
	{
		if ( area < 0 || WorldPosition != areaAt )
		{
			areaAt = WorldPosition;
			area = Doom3Areas.Get( Scene )?.AreaOf( Box.Center + areaAt ) ?? -1;
		}
		return area;
	}

	int area = -1;
	Vector3 areaAt;

	/// <summary>When nobody could come to it any more, or -1, and whether it has ever been awake.</summary>
	int unseenSince = -1;
	bool awakened;

	/// <summary>Its eyes shut and open again, at random between <c>blink_min</c> and <c>blink_max</c> seconds (0x1000f740).</summary>
	void Blink( int now )
	{
		if ( nextBlink > now )
			return;
		bool first = nextBlink == 0;
		float min = Number( "blink_min", 0.5f ), max = Number( "blink_max", 8 );
		nextBlink = now + (int)((min + Random.Shared.NextSingle() * (max - min)) * 1000);
		var animator = headAnimator ?? bodyAnimator;
		if ( !first && animator.Find( "blink" ) is > 0 and var blink )
			animator.Play( ActorAnimator.Eyelids, blink, now, 1000 / 24 );
	}

	/// <summary>What it says to itself, when next, and how long it's quiet between (seconds).</summary>
	string chatter;
	int nextChatter;
	float chatterMin, chatterMax;

	/// <summary>
	/// What it says from now on (0x100b3ba0): with an enemy <c>snd_chatter_combat</c>, else <c>snd_chatter</c> unless it has
	/// <c>no_idle_chatter</c>; nothing while it's hidden.
	/// </summary>
	void SetChatter()
	{
		bool fights = enemy is not null;
		chatter = Entity.IsHidden || !fights && Whole( "no_idle_chatter" ) != 0 ? null : fights ? "snd_chatter_combat" : "snd_chatter";
		if ( string.IsNullOrEmpty( chatter is null ? null : Key( chatter ) ) )
		{
			chatter = null;
			return;
		}
		chatterMin = Number( fights ? "chatter_combat_min" : "chatter_min", 5 );
		chatterMax = Number( fights ? "chatter_combat_max" : "chatter_max", 10 );
		nextChatter = ChatterAfter( Scripts.EventTime );
	}

	int ChatterAfter( int now ) => now + (int)((chatterMin + Random.Shared.NextSingle() * (chatterMax - chatterMin)) * 1000);

	/// <summary>0x100b3eb0.</summary>
	void Chatter( int now )
	{
		if ( IsDead || chatter is null || now < nextChatter )
			return;
		PlaySound( chatter, 1 );
		nextChatter = ChatterAfter( now );
	}

	/// <summary>
	/// The next of the animations that one with <c>num_cinematics</c> plays instead of thinking, <c>anim1</c> on (PlayCinematic,
	/// 0x100b2510); after the last it's hidden, unless <c>cinematic_no_hide</c>, activates its targets and thinks no more.
	/// </summary>
	void PlayScene()
	{
		if ( scene >= scenes )
		{
			if ( Whole( "cinematic_no_hide" ) == 0 )
				Hide();
			scene = 0;
			Entity.ActivateTargets( Scripts.LocalPlayer );
			stopped = true;
			return;
		}
		Show();
		scene++;
		if ( Key( $"anim{scene}" ) is not { } name )
		{
			Log.Warning( $"missing 'anim{scene}' key on {Entity.EntityName}" );
			return;
		}
		script.Channels[ActorAnimator.Head].Disabled = script.Channels[ActorAnimator.Legs].Disabled = true;
		foreach ( var channel in script.Channels )
			if ( channel is not null )
				channel.Blend = channel.LastBlend = 0;
		script.Now = Scripts.EventTime;
		script.Play( ActorAnimator.Torso, name, false );
		Publish();
	}

	/// <summary>
	/// Activated (0x100be6b0): a dead one does nothing, as those that an archvile has yet to raise don't; one with scenes
	/// plays them; else its script is told, and whoever did it, or the player if it wasn't one, becomes its enemy unless
	/// they're on its side.
	/// </summary>
	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || IsDead || !SetUpHost() || GetFlag( "AI_DEAD" ) )
			return;
		unseenSince = -1;
		stopped = false;
		if ( scenes > 0 )
		{
			PlayScene();
			return;
		}
		if ( !script.Started )
			Construct();
		SetFlag( "AI_ACTIVATED", true );
		var player = Doom3Entity.PlayerOf( activator )?.GameObject ?? Scripts.LocalPlayer;
		if ( player.IsValid() && Scripts.Players.EntityOf( player ) is { } other && IsHostileTo( other ) )
			SetEnemy( other );
	}

	// ---- Its enemy

	static bool IsDeadEntity( ScriptEntity other )
	{
		if ( other.IsRemoved )
			return true;
		var go = Doom3EntityEvents.ObjectOf( other );
		if ( !go.IsValid() )
			return true;
		if ( go.Components.Get<Doom3Actor>( FindMode.EverythingInSelf ) is { } actor )
			return actor.IsDead;
		return go.Components.Get<IDamageable>( FindMode.EverythingInSelfAndDescendants ) is { Health: <= 0 };
	}

	/// <summary>The living player nearest to it, or null.</summary>
	internal ScriptEntity NearestPlayer()
	{
		if ( Doom3Actors.Get( Scene ) is not { } system )
			return null;
		GameObject nearest = null;
		float distance = float.MaxValue;
		foreach ( var player in system.Players )
		{
			if ( !player.IsValid() || player.WorldPosition.DistanceSquared( WorldPosition ) is var away && away >= distance
				|| player.Components.Get<IDamageable>( FindMode.EverythingInSelfAndDescendants ) is { Health: <= 0 } )
				continue;
			(nearest, distance) = (player.GameObject, away);
		}
		return system.EntityOf( nearest );
	}

	/// <summary>0x100bcb80.</summary>
	void SetEnemy( ScriptEntity other )
	{
		if ( IsDead )
		{
			ClearEnemy();
			return;
		}
		SetFlag( "AI_ENEMY_DEAD", false );
		if ( other is null )
		{
			ClearEnemy();
			return;
		}
		if ( enemy == other )
			return;
		enemy = other;
		if ( IsDeadEntity( other ) )
		{
			ClearEnemy();
			SetFlag( "AI_ENEMY_DEAD", true );
		}
		else if ( EnemyObject is { } known )
		{
			// 0x100bcc49: where it is now, whether it's seen or not.
			enemyReachableAt = StandsAt( known ) ?? FloorUnder( known ) ?? known.WorldPosition;
			KnowEnemy( known );
			SetChatter();
		}
	}

	/// <summary>0x100b81e0: a move toward it ends too.</summary>
	void ClearEnemy()
	{
		if ( move.Command is MoveCommand.FaceEnemy or MoveCommand.ToEnemy )
			StopMove( MoveStatus.DestinationNotFound );
		enemy = null;
		SetFlag( enemyInViewField, false );
		SetFlag( enemyVisibleField, false );
		SetFlag( "AI_ENEMY_DEAD", true );
		SetChatter();
	}

	// ---- Turning

	/// <summary>
	/// A frame's turn toward where it's to face (0x100b0d40): the speed grows with what's left, up to its turn rate; not
	/// while an animation says not to, and with one that turns it itself as far as that has it.
	/// </summary>
	void Turn( int now )
	{
		if ( turnRate == 0 )
			return;
		bool legsRest = script.Channels[ActorAnimator.Legs].IsIdle || script.IsDone( ActorAnimator.Legs, 0 );
		var blend = bodyAnimator.Channels[legsRest ? ActorAnimator.Torso : ActorAnimator.Legs].Newest;
		var playing = bodyAnimator.ClipOf( blend );
		if ( playing?.Animation.Flags.HasFlag( Formats.AnimationFlags.NoTurn ) == true )
			return;
		if ( animTurnAngles != 0 && playing?.Turn is not null )
		{
			SetYaw( animTurnYaw + playing.TurnAt( now - blend.Start, animTurnAmount / animTurnAngles ) );
			return;
		}
		float left = MathX.NormalizeDegrees( idealYaw - yaw );
		if ( left > 180 )
			left -= 360;
		if ( left == 0 )
		{
			turnSpeed = 0;
			return;
		}
		turnSpeed = Math.Clamp( turnSpeed + 0.96f * left, -turnRate, turnRate );
		float step = turnSpeed * FrameSeconds;
		if ( left < 0 && step <= left || left > 0 && step >= left )
		{
			step = left;
			turnSpeed = left / FrameSeconds;
		}
		SetYaw( yaw + step );
	}

	void SetYaw( float to )
	{
		to = MathX.NormalizeDegrees( to );
		if ( to > 180 )
			to -= 360;
		if ( to == yaw )
			return;
		yaw = to;
		WorldRotation = Rotation.FromYaw( yaw );
	}

	/// <summary>0x100b1330: not toward what it's as good as on.</summary>
	bool TurnToward( Vector3 point )
	{
		if ( (point - WorldPosition).WithZ( 0 ).LengthSquared > (enemy is null ? 0.01f : 4) )
			idealYaw = YawTo( point );
		return IsFacingIdeal();
	}

	float YawTo( Vector3 point ) => MathF.Atan2( point.y - WorldPosition.y, point.x - WorldPosition.x ).RadianToDegree();

	/// <summary>0x100ad810.</summary>
	bool IsFacingIdeal()
	{
		if ( turnRate == 0 )
			return true;
		float left = MathX.NormalizeDegrees( idealYaw - yaw );
		if ( MathF.Min( left, 360 - left ) >= 0.01f )
			return false;
		SetYaw( idealYaw );
		return true;
	}

	// ---- Hiding

	/// <summary>idAI's Hide (0x100b9570): it takes no damage, says nothing and forgets where it was going.</summary>
	void Hide()
	{
		takesDamage = false;
		Doom3EntitySync.Hide( Entity, true );
		Entity.Components.Get<Doom3SoundEmitter>()?.Stop( AmbientChannel );
		SetChatter();
		SetFlag( "AI_ENEMY_IN_FOV", false );
		SetFlag( "AI_ENEMY_VISIBLE", false );
		StopMove( MoveStatus.Done );
	}

	/// <summary>idAI's Show (0x100b95d0).</summary>
	void Show()
	{
		if ( !Entity.IsHidden )
			return;
		Doom3EntitySync.Hide( Entity, false );
		takesDamage = Whole( "noDamage" ) == 0;
		StartAmbientSound();
		SetChatter();
	}

	/// <summary>The channel of <c>snd_ambient</c>, which goes on until it's hidden or dies (0x100b966b).</summary>
	const int AmbientChannel = 12;

	void StartAmbientSound() => Doom3SoundEmitter.For( Entity )?.StartKey( "snd_ambient", AmbientChannel );
}
