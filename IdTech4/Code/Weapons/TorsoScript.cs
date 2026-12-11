using IdTech4.Scripting;

namespace IdTech4.Weapons;

/// <summary>What a <see cref="TorsoScript"/> needs from the world: the player model's torso animations.</summary>
public interface ITorsoWorld
{
	/// <summary>
	/// The animation a name stands for on the torso, as idActor's GetAnim finds it (base gamex86.dll 0x100108d6..0x1001090e):
	/// with the weapon's prefix first (<c>machinegun_idle</c>), else the name alone; null if there's neither. Its full name,
	/// frame count and rate.
	/// </summary>
	(string Name, int Frames, float Rate)? FindTorsoAnim( string name );

	/// <summary>A torso animation started at a game time, blending in over so many milliseconds.</summary>
	void TorsoAnimStarted( string name, int startMs, int blendMs, bool cycle );

	/// <summary>A script warning, once per kind.</summary>
	void Warn( string message );
}

/// <summary>
/// The player's torso animation channel as the game runs it: the player's script object (<c>player</c>,
/// <c>ai_player.script</c>) with its torso state functions (<c>Torso_Idle</c>, <c>Torso_Fire</c>, ...) on a state thread
/// of their own, and the game's side of it (the <c>AI_*</c> flags it sets, and the functions it calls on weapon events).
/// Only the torso: the legs stay with the engine's body. Every behaviour names where in base gamex86.dll it was found.
/// </summary>
/// <remarks>
/// <para>idActor keeps an idAnimState per channel (torso at +0xED0): its state name, blend frames (+0x24), thread (+0x34).
/// animState (0x100105F0 → SetState 0x1000E740) finds the function, calls it on the state's thread with its stack cleared
/// and keeps the blend frames for the first animation. Here, as the weapon's <c>weaponState</c>, the change is noted and
/// made the next time the thread is run in the same frame (<see cref="Update"/>), which starts the new state in the frame
/// it was asked for.</para>
/// <para>playAnim / playCycle (0x1000E830 / 0x1000E880): blended in over the blend frames at 24 a second (integer ms), which
/// are then cleared. animDone (0x1000E8D0): false while a cycle plays, else the end less the blend frames has come.</para>
/// <para>The game's side (idPlayer::UpdateWeapon 0x10079ce0 and FireWeapon 0x10079120): at the start of the weapon
/// update <c>AI_RELOAD</c> follows whether the weapon reloads, and on its rise <c>ReloadWeapon</c> is called
/// (0x10079d6b..0x10079dab); <c>AI_WEAPON_FIRED</c> is cleared before the fire (0x1007a173) and set when the weapon fires
/// (0x10070400, from launchProjectiles 0x100a74b7 and melee 0x100a5b5d); <c>AI_ATTACK_HELD</c> is set when the trigger
/// fires the weapon (0x1007921d) and cleared on release (0x1007a1ac). The weapon's <c>weaponRising</c> and
/// <c>weaponLowering</c> call the player's <c>RaiseWeapon</c> and <c>LowerWeapon</c> (0x1006D4C0 / 0x1006D4A0), each run
/// at once (0x1000FB00 + 0x1000FB50).</para>
/// </remarks>
public sealed class TorsoScript
{
	public const int ChannelTorso = 1;

	readonly ScriptRuntime runtime;
	readonly ITorsoWorld world;
	readonly ScriptEntity player;
	readonly ScriptEntity weapon;
	readonly ScriptThread thread;
	readonly ScriptField weaponFired, attackHeld, reloading;

	/// <summary>The torso state function it's in, and the one asked for (null for none).</summary>
	public string State { get; private set; } = "";
	string idealState;
	int idealBlend;

	/// <summary>Blend frames for the next animation (idAnimState +0x24).</summary>
	int animBlendFrames;

	/// <summary>Game time of the frame being run, in milliseconds.</summary>
	public int Time { get; private set; }

	/// <summary>The animation playing: its full name, when it ends (-1 while it cycles).</summary>
	public string Anim { get; private set; }
	int animEnd = -1;

	/// <summary>Whether the scripts have the player's object (<c>player</c>), without which nothing is run.</summary>
	public bool IsLinked { get; }

	/// <summary>
	/// The torso of <paramref name="player"/> (the entity scripts see as the weapon's owner, given the <c>player</c> object)
	/// holding <paramref name="weapon"/> (<c>getWeaponEntity</c>), on a runtime, playing into a world.
	/// </summary>
	public TorsoScript( ScriptRuntime runtime, ITorsoWorld world, ScriptEntity player, ScriptEntity weapon )
	{
		this.runtime = runtime;
		this.world = world;
		this.player = player;
		this.weapon = weapon;
		var type = runtime.Program.FindObject( "player" );
		IsLinked = type is not null;
		if ( !IsLinked )
			return;
		player.SetObject( type );
		weaponFired = type.FindField( "AI_WEAPON_FIRED" );
		attackHeld = type.FindField( "AI_ATTACK_HELD" );
		reloading = type.FindField( "AI_RELOAD" );
		thread = runtime.CreateHostThread( $"{player.Name}_torso", this );
		// The player's script object starts its torso in Torso_Idle (player::init); its legs aren't run here.
		SetState( "Torso_Idle", 0 );
	}

	void Set( ScriptField field, bool value )
	{
		if ( IsLinked && field is not null )
			player.Fields[field.Index] = ScriptValue.FromBool( value );
	}

	bool Get( ScriptField field ) => IsLinked && field is not null && player.Fields[field.Index].X != 0;

	/// <summary>The start of the game's weapon update: <c>AI_RELOAD</c> follows the weapon's reloading, <c>ReloadWeapon</c> on its rise; <c>AI_WEAPON_FIRED</c> cleared.</summary>
	public void BeginWeaponFrame( int time, bool weaponReloading )
	{
		Time = time;
		if ( !IsLinked )
			return;
		if ( weaponReloading )
		{
			if ( !Get( reloading ) )
			{
				Set( reloading, true );
				CallFunction( "ReloadWeapon" );
			}
		}
		else
		{
			Set( reloading, false );
		}
		Set( weaponFired, false );
	}

	/// <summary>The trigger fired the weapon (<c>AI_ATTACK_HELD</c> on), or was let go (off).</summary>
	public void AttackHeld( bool held ) => Set( attackHeld, held );

	/// <summary>The weapon fired a shot or a swing (idPlayer 0x10070400).</summary>
	public void WeaponFired() => Set( weaponFired, true );

	/// <summary>The weapon's <c>weaponRising</c>: the player's <c>RaiseWeapon</c>.</summary>
	public void RaiseWeapon() => CallFunction( "RaiseWeapon" );

	/// <summary>The weapon's <c>weaponLowering</c>: the player's <c>LowerWeapon</c>.</summary>
	public void LowerWeapon() => CallFunction( "LowerWeapon" );

	void CallFunction( string name )
	{
		if ( IsLinked && player.ObjectType.FindMethod( name ) is { } function )
			runtime.Call( function, player, default, this );
	}

	/// <summary>
	/// The torso's state thread, once a game frame after the weapon's (idAnimState's update: its thread executed). A state
	/// asked for is gone to and run in the same frame, up to 10 times.
	/// </summary>
	public void Update( int time )
	{
		Time = time;
		if ( !IsLinked )
			return;
		if ( idealState is not null )
			SetState( idealState, idealBlend );
		int count = 10;
		while ( (runtime.RunHostThread( thread ) || idealState is not null) && count-- > 0 )
		{
			if ( idealState is not null )
				SetState( idealState, idealBlend );
		}
	}

	/// <summary>SetState (0x1000E740): the state function from its start, the blend frames kept for its first animation.</summary>
	void SetState( string name, int blendFrames )
	{
		idealState = null;
		if ( player.ObjectType.FindMethod( name ) is not { } function )
		{
			world.Warn( $"Can't find function '{name}' in object '{player.ObjectType.Name}'" );
			return;
		}
		runtime.SetFunction( thread, function, player );
		State = name;
		animBlendFrames = blendFrames;
	}

	public void Stop()
	{
		if ( thread is not null )
			runtime.Kill( thread );
		runtime.KillOwnedBy( this );
	}

	void PlayAnim( string name, bool cycle, ref ScriptCall c )
	{
		int blend = animBlendFrames * 1000 / 24;
		animBlendFrames = 0;
		if ( world.FindTorsoAnim( name ) is not { } anim )
		{
			world.Warn( $"missing torso animation '{name}'" );
			c.Return( 0f );
			return;
		}
		Anim = anim.Name;
		animEnd = cycle ? -1 : Time + Length( anim.Frames, anim.Rate );
		world.TorsoAnimStarted( anim.Name, Time, blend, cycle );
		c.Return( 1f );
	}

	/// <summary>How long an animation plays in whole milliseconds (idMD5Anim's length, 0x100cafc9).</summary>
	public static int Length( int frames, float rate ) => rate <= 0 || frames <= 0 ? 0 : ((frames - 1) * 1000 + (int)rate - 1) / (int)rate;

	/// <summary>The torso's events on the player entity; false for anything else.</summary>
	public bool TryCall( ref ScriptCall c )
	{
		if ( !IsLinked )
			return false;
		switch ( c.Name )
		{
			case "animState":
				if ( (int)c.Float( 0 ) == ChannelTorso )
				{
					var name = c.String( 1 );
					if ( player.ObjectType.FindMethod( name ) is null )
						world.Warn( $"Can't find function '{name}' in object '{player.ObjectType.Name}'" );
					idealState = name;
					idealBlend = (int)c.Float( 2 );
					if ( c.Thread == thread )
						ScriptRuntime.Halt( c.Thread );
				}
				return true;
			case "playAnim":
			case "playCycle":
				if ( (int)c.Float( 0 ) == ChannelTorso )
					PlayAnim( c.String( 1 ), c.Name == "playCycle", ref c );
				else
					c.Return( 0f );
				return true;
			case "animDone":
				c.Return( (int)c.Float( 0 ) != ChannelTorso || animEnd >= 0 && animEnd - (int)c.Float( 1 ) * 1000 / 24 <= Time );
				return true;
			case "hasAnim":
				c.Return( world.FindTorsoAnim( c.String( 1 ) ) is not null );
				return true;
			case "setBlendFrames":
				if ( (int)c.Float( 0 ) == ChannelTorso )
					animBlendFrames = (int)c.Float( 1 );
				return true;
			case "getBlendFrames":
				c.Return( (int)c.Float( 0 ) == ChannelTorso ? (float)animBlendFrames : 0f );
				return true;
			case "getWeaponEntity":
				c.Return( weapon );
				return true;
			// The legs aren't run here; pain, death and teleports don't happen to the holder's torso yet.
			case "overrideAnim":
			case "finishAction":
				return true;
			case "getPainAnim":
				c.Return( "" );
				return true;
		}
		return false;
	}
}
