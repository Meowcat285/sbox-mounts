using IdTech4.Scripting;

namespace IdTech4.Weapons;

/// <summary>What a weapon's script is doing, as the game's weapon status (idWeapon +0x674, base gamex86.dll).</summary>
public enum WeaponStatus
{
	/// <summary><c>weaponReady</c> (0x100a2ac0).</summary>
	Ready = 0,
	/// <summary><c>weaponOutOfAmmo</c> (0x100a2b00).</summary>
	OutOfAmmo = 1,
	/// <summary><c>weaponReloading</c> (0x1009f9b0).</summary>
	Reloading = 2,
	/// <summary><c>weaponHolstered</c> (0x100a2b30).</summary>
	Holstered = 3,
	/// <summary><c>weaponRising</c> (0x100a2b60).</summary>
	Rising = 4,
	/// <summary><c>weaponLowering</c> (0x100a2b90).</summary>
	Lowering = 5,
}

/// <summary>An animation of a weapon's view model, as its model declaration has it.</summary>
public sealed record WeaponAnim( string Name, string Sequence, int Frames, float Rate, IReadOnlyList<WeaponFrameCommand> Commands );

/// <summary>A frame command of an animation: on a frame (from 1), a command and its argument.</summary>
public readonly record struct WeaponFrameCommand( int Frame, string Command, string Argument );

/// <summary>
/// What a <see cref="WeaponScript"/> needs from the weapon in the world. Ammo is in the game's terms: what's carried of
/// the weapon's ammo type counts what's in its clip too.
/// </summary>
public interface IWeaponWorld
{
	/// <summary>Its entityDef, such as <c>weapon_pistol</c>.</summary>
	string Definition { get; }

	/// <summary>A key of its entityDef, or null.</summary>
	string Key( string key );

	int ClipSize { get; }
	int AmmoRequired { get; }
	bool PowerAmmo { get; }
	bool HasAmmoType { get; }

	/// <summary>How much of its ammo type is carried, the clip included.</summary>
	int AmmoCount { get; }

	/// <summary>What's in its clip (idWeapon's ammoClip).</summary>
	int Clip { get; }

	/// <summary>Make what's carried and what's in the clip so (in the game's terms).</summary>
	void SetAmmo( int count, int clip );

	/// <summary>
	/// Whether the game's code keeps the clip apart from what's carried, as Resurrection of Evil's does (d3xp gamex86.dll: the
	/// inventory's ammo doesn't count the clip, which a shot takes from alone and a reload fills from the inventory; see
	/// <see cref="WeaponScript"/>). Base Doom 3's counts the clip as carried. <see cref="AmmoCount"/> counts it either way.
	/// </summary>
	bool ClipApart => false;

	/// <summary>
	/// <c>launchProjectilesEllipse</c> (d3xp 0x100BAFD0): so many projectiles, each off the view by up to <paramref name="spreadA"/>
	/// degrees across and <paramref name="spreadB"/> up and down, launched with <paramref name="launchPower"/> and damage power 1.
	/// </summary>
	void LaunchProjectilesEllipse( int count, float spreadA, float spreadB, float fuseOffset, float launchPower ) { }

	/// <summary>Another weapon's entityDef is carried (the owner's <c>weaponAvailable</c>, d3xp 0x1008A120).</summary>
	bool HasWeapon( string definition ) => false;

	/// <summary>
	/// <c>launchPowerup</c> (d3xp 0x100BB870) once its ammo is spent: the shot parms, the muzzle flash, and the owner given a
	/// powerup by name for so many seconds.
	/// </summary>
	void LaunchPowerup( string powerup, float seconds ) { }

	/// <summary>The owner's <c>isPowerupActive</c> (d3xp 0x1007A870), by the game's powerup number.</summary>
	bool IsPowerupActive( int powerup ) => false;

	/// <summary>A weapon light (<c>weapon_lightN</c>) or particle (<c>weapon_particleN</c>) by name turned on or off (d3xp 0x100BC720..0x100BC940).</summary>
	void WeaponLight( string name, bool on ) { }
	void WeaponParticle( string name, bool on ) { }

	/// <summary><c>startWeaponSmoke</c> / <c>stopWeaponSmoke</c> (d3xp 0x100B5450 / 0x100B5460): the muzzle smoke at the def's <c>smoke_joint</c>.</summary>
	void WeaponSmoke( bool on ) { }

	/// <summary>The grabber's state (d3xp idWeapon +0x1164) as <c>grabberHasTarget</c> gives it: -1 off, 0 nothing, 1 aimed at something, 2 holding it, 3 thrown.</summary>
	int GrabberState => -1;

	/// <summary><c>grabber( on )</c> (d3xp 0x100B5390) and <c>grabberGrabDistance</c> (0x100B53C0).</summary>
	void Grabber( bool on ) { }
	void GrabberDistance( float distance ) { }

	/// <summary>An animation by the name a script plays, chosen as the game chooses one; null if there's none.</summary>
	WeaponAnim FindAnim( string name );

	/// <summary>An animation started at a game time, blending in over so many milliseconds.</summary>
	void AnimStarted( WeaponAnim anim, int startMs, int blendMs, bool cycle );

	/// <summary>A sound shader, or a key naming one, on a channel (<c>SND_CHANNEL_*</c>).</summary>
	void StartSound( string shaderOrKey, int channel );
	void StopSound( int channel );

	/// <summary>A sound that a key of its projectile names, played by the projectile in the hand (the grenade's throw).</summary>
	void StartProjectileSound( string key, int channel );

	void LaunchProjectiles( int count, float spread, float fuseOffset, float launchPower, float damagePower );

	/// <summary>Throw out a casing now (<c>ejectBrass</c>; the game's EjectBrass, gamex86.dll 0x100a3140).</summary>
	void EjectBrass() { }

	/// <summary>A melee attack; whether something was hit.</summary>
	bool Melee();

	void SetSkin( string skin );
	void Flashlight( bool on );
	void SetLightParm( int parm, float value );
	void SetShaderParm( int parm, float value );
	/// <summary>A state value of the weapon's GUI (its def's <c>gui</c>): what its script's <c>setGuiParm</c> sets, and UpdateGUI.</summary>
	void SetGuiParm( string key, string value );

	/// <summary>Whether it has a GUI (its def's <c>gui</c>), which UpdateGUI feeds.</summary>
	bool HasGui => false;

	/// <summary>Turn a joint of the view model (or of the model held in third person) in its own space.</summary>
	void SetJointAngles( bool worldModel, string joint, Vector3 angles );

	/// <summary>A frame command that isn't a sound, a skin or an object call.</summary>
	void FrameCommand( string command, string argument );

	Vector3 Origin { get; }
	Vector3 ViewAngles { get; }
	bool IsInvisible { get; }
	bool AutoReload { get; }

	/// <summary>Pick the best weapon to switch to, as the player's NextBestWeapon (base gamex86.dll 0x10070d40).</summary>
	void NextBestWeapon();

	/// <summary>The entityDef of what's to be held (the player's ideal weapon).</summary>
	string IdealWeapon { get; }
	string PreviousWeapon { get; }
	void SelectWeapon( string definition );

	/// <summary>
	/// The owner's <c>openPDA</c> (idPlayer, base gamex86.dll 0x1007c2e0): outside multiplayer it toggles the PDA's screen
	/// (TogglePDA 0x1007b690), so it opens it from the PDA's Idle and would close it if it were open.
	/// </summary>
	void TogglePda() { }

	/// <summary>The owner's <c>inPDA</c> (0x1006dad0): whether the PDA's screen is open (idPlayer +0x141C).</summary>
	bool InPda => false;

	/// <summary>
	/// Radius damage from the weapon by a damage entityDef. True when it's applied on another machine (a client's weapon asks
	/// the host), so what it does to the holder is known only once <see cref="WeaponScript.DamageAnswered"/> is called.
	/// </summary>
	bool RadiusDamage( string damage );

	/// <summary>
	/// <c>sys.spawn</c> from the weapon's script (the BFG's overcharge and the grenade's explosion in the hand): an entity made
	/// from spawn args that have its <c>classname</c>, given back as what the script's events on it go to; null if nothing
	/// could be made.
	/// </summary>
	IScriptEventHandler Spawn( Dictionary<string, string> args ) => null;

	/// <summary>
	/// The player's SelectWeapon( previousWeapon, false ) (base gamex86.dll 0x10071120), which FireWeapon calls for the soul
	/// cube (0x1007927f): the weapon held before, if it's still carried and has ammo or may be taken out empty.
	/// </summary>
	void SelectPreviousWeapon() { }

	/// <summary>A named event on the owner's HUD (<c>soulCubeNotReady</c>). The mount has no Doom 3 HUD; traces see it.</summary>
	void HudEvent( string name ) { }

	/// <summary>The script went to a state (for traces).</summary>
	void StateChanged( string state ) { }

	/// <summary>A script warning, once per kind.</summary>
	void Warn( string message );
}

/// <summary>The input a weapon is given each game frame.</summary>
public struct WeaponInput
{
	/// <summary>The attack button is down.</summary>
	public bool Attack;

	/// <summary>Reload was pressed since the last frame (the game's reload impulse).</summary>
	public bool Reload;

	/// <summary>Another weapon is to be held (the player's ideal weapon isn't this one).</summary>
	public bool WantsSwitch;

	/// <summary>
	/// The PDA's screen is open: the player's weapon update and fire don't run (the game runs Weapon_GUI instead, base
	/// gamex86.dll ~0x1007a5bd → 0x1007a2d0, whose clicks go to the screen), but the weapon's script does.
	/// </summary>
	public bool InPda;
}

/// <summary>
/// Runs a weapon's script object (<c>weapon_scriptobject</c>) the way the game's idWeapon does, with the player's side of it
/// (idPlayer's weapon update and fire), on one game frame at a time. Engine-free: what it needs of the world is an
/// <see cref="IWeaponWorld"/>. Every behaviour names where in base gamex86.dll it was found.
/// </summary>
/// <remarks>
/// The game keeps one persistent thread per weapon with manual control (made at spawn, run only from UpdateScript), and
/// the same idWeapon entity takes each weapon's def in turn; here each weapon has its own, which starts out holstered, as
/// the game's entity is when it takes a new def (nothing in Clear or GetWeaponDef sets the status).
/// </remarks>
public sealed class WeaponScript : IScriptEventHandler
{
	public ScriptRuntime Runtime { get; }
	public IWeaponWorld World { get; }
	public ScriptEntity Entity { get; }
	public ScriptObjectType Type { get; }

	/// <summary>The owner as scripts see it (<c>getOwner</c>).</summary>
	public ScriptEntity Owner { get; }

	readonly ScriptThread thread;
	readonly ScriptField attack, reload, netReload, netEndReload, netFiring, raise, lower;

	/// <summary>Where the holder's torso animations go; with it set, the player's torso script runs with the weapon (see <see cref="TorsoScript"/>).</summary>
	public ITorsoWorld TorsoWorld { get; set; }

	/// <summary>The holder's torso channel, while the script runs and <see cref="TorsoWorld"/> is set.</summary>
	public TorsoScript Torso { get; private set; }

	/// <summary>Whether its script object is made and runs (idWeapon +0x6C4).</summary>
	public bool IsLinked { get; private set; }

	public WeaponStatus Status { get; private set; } = WeaponStatus.Holstered;

	/// <summary>The state function it's in (idWeapon +0x67C).</summary>
	public string State { get; private set; } = "";

	/// <summary>The state that <c>weaponState</c> asked for, to go to on this frame (idWeapon +0x69C), or null.</summary>
	string idealState;

	/// <summary>Blend frames for the next animation (idWeapon +0x6BC).</summary>
	int animBlendFrames;

	/// <summary>Game time in milliseconds of the frame being run.</summary>
	public int Time { get; private set; }

	/// <summary>
	/// When the attack button last went on with something to fire (idWeapon +0xB80, set by BeginAttack 0x100a1580 every frame
	/// the button is held unless it's out of ammo; 0 from Clear, 0x100a39b0): what the nozzle glow fades from.
	/// </summary>
	public int AttackTime { get; private set; }

	/// <summary>The animation playing, when it started and when it ends (idWeapon +0x6C0; -1 for one that cycles).</summary>
	public WeaponAnim Anim { get; private set; }
	public int AnimStart { get; private set; }
	public int AnimEnd { get; private set; }
	public bool AnimCycles { get; private set; }
	int nextCommand, cycleStart;

	/// <summary>Whether the attack button was down last frame (the player's oldButtons).</summary>
	bool wasAttacking;

	/// <summary>The projectile <c>createProjectile</c> made, which the next launch is (the grenade in the hand).</summary>
	ScriptEntity heldProjectile;
	ScriptEntity worldModel;
	readonly List<string> joints = [];

	/// <summary>Whether the owner may drop it when killed (<c>allowDrop</c>, idWeapon +0xACA).</summary>
	public bool AllowDrop { get; private set; } = true;

	/// <summary>
	/// The game time (ms) a <c>sys.radiusDamage</c> went to the host whose answer the weapon's thread waits for, or -1. See
	/// <see cref="AddSystemNatives"/>.
	/// </summary>
	int damageAskedMs = -1;

	/// <summary>
	/// How long the thread waits for the host's answer to its radius damage before it carries on anyway, in ms: the answer is
	/// a reliable RPC, so this only covers a host that dropped the request (the weapon gone there first).
	/// </summary>
	const int DamageAnswerTimeoutMs = 2000;

	/// <summary>The thread waits on its own weapon until the host has applied the radius damage it asked for.</summary>
	internal void AwaitDamage( ScriptThread caller )
	{
		damageAskedMs = Time;
		caller.WaitUntilIdle( Entity );
	}

	/// <summary>The host has applied the radius damage this weapon asked for, and its holder lived: its thread carries on.</summary>
	public void DamageAnswered() => damageAskedMs = -1;

	/// <summary>Whether its thread is still waiting for the host to apply its radius damage.</summary>
	bool IScriptEventHandler.IsBusy
	{
		get
		{
			if ( damageAskedMs >= 0 && Time - damageAskedMs > DamageAnswerTimeoutMs )
			{
				World.Warn( "no answer from the host to the weapon's radius damage; its script carries on" );
				damageAskedMs = -1;
			}
			return damageAskedMs >= 0;
		}
	}

	public WeaponScript( ScriptRuntime runtime, ScriptObjectType type, IWeaponWorld world, string name )
	{
		Runtime = runtime;
		World = world;
		Type = type;
		Entity = new ScriptEntity( name, this );
		Owner = new ScriptEntity( "player", new OwnerEvents( this ) );
		thread = runtime.CreateHostThread( name, this );
		ScriptField Field( string field ) => type?.FindField( field );
		attack = Field( "WEAPON_ATTACK" );
		reload = Field( "WEAPON_RELOAD" );
		netReload = Field( "WEAPON_NETRELOAD" );
		netEndReload = Field( "WEAPON_NETENDRELOAD" );
		netFiring = Field( "WEAPON_NETFIRING" );
		raise = Field( "WEAPON_RAISEWEAPON" );
		lower = Field( "WEAPON_LOWERWEAPON" );
	}

	/// <summary>What kind of entity it is, for coverage.</summary>
	public string Kind => "idWeapon";

	bool Get( ScriptField field ) => IsLinked && field is not null && Entity.Fields[field.Index].X != 0;

	void Set( ScriptField field, bool value )
	{
		if ( IsLinked && field is not null )
			Entity.Fields[field.Index] = ScriptValue.FromBool( value );
	}

	/// <summary>Whether the trigger is held as the script sees it (<c>WEAPON_ATTACK</c>).</summary>
	public bool IsAttacking => Get( attack );

	/// <summary>
	/// Make its script object and run its constructor at once, as idWeapon's ConstructScriptObject (vtable slot 0xB8, base
	/// gamex86.dll 0x100a2390): every field cleared, then <c>init</c> on the weapon's own thread, run until it waits.
	/// GetWeaponDef (0x100a3a40) does this, sets it linked, and (0x100a4cc0) has the skin updated.
	/// </summary>
	public void Construct( int time )
	{
		if ( Type is null || IsLinked )
			return;
		Time = time;
		AttackTime = 0;
		// GetWeaponDef makes its GUI new (0x100a4882: FindGui, forceUnique) before the script object.
		guiAmmo = null;
		// GetWeaponDef starts the hum on the body channel before the script object is made (0x100a4c88).
		if ( HumSound is not null )
			World.StartSound( HumSound, SoundChannel.Body );
		Entity.SetObject( Type );
		IsLinked = true;
		idealState = null;
		damageAskedMs = -1;
		State = "";
		Torso = TorsoWorld is null ? null : new TorsoScript( Runtime, TorsoWorld, Owner, Entity );
		Torso?.BeginWeaponFrame( time, false );
		if ( Type.FindMethod( "init" ) is { } init )
		{
			Runtime.SetFunction( thread, init, Entity );
			Runtime.RunHostThread( thread );
		}
		CallScript( "UpdateSkin" );
	}

	/// <summary>
	/// End its script, as idWeapon's DeconstructScriptObject (vtable slot 0xBC, 0x100a2400) when the weapon is put away for
	/// another or removed: the object's <c>destroy</c> run at once on its thread, then the object freed and the fields gone.
	/// </summary>
	public void Destruct()
	{
		if ( !IsLinked )
			return;
		if ( Type.FindMethod( "destroy" ) is { } destroy )
		{
			Runtime.SetFunction( thread, destroy, Entity );
			Runtime.RunHostThread( thread );
		}
		Runtime.Kill( thread );
		// Threads its script started on a function of no object (doom_util's delayRemoveThread, which removes the BFG's
		// overcharge explosion 2 s on) aren't the weapon's: the game's weapon has only its own thread, which is all that its
		// script object's end stops, so they carry on (an assumption from the scripts' form, not traced). Those running on
		// its object end with it.
		foreach ( var started in Runtime.Threads )
		{
			if ( started is { IsDone: false } && started != thread && started.Owner == this && started.Self is null )
				started.Owner = null;
		}
		Runtime.KillOwnedBy( this );
		Torso?.Stop();
		Torso = null;
		IsLinked = false;
		idealState = null;
		heldProjectile = null;
		damageAskedMs = -1;
		Entity.SetObject( null );
		Status = WeaponStatus.Holstered;
	}

	/// <summary>
	/// Call a function of its script object at once on its thread, as the game calls <c>OwnerDied</c>, <c>EnterCinematic</c>
	/// and the rest (SetState and Execute, e.g. 0x100a4cf0).
	/// </summary>
	public void CallScript( string function )
	{
		if ( !IsLinked || Type.FindMethod( function ) is not { } method )
			return;
		if ( function == "UpdateSkin" )
		{
			// 0x1009f600 runs UpdateSkin on a thread of its own, the weapon's carrying on as it was.
			Runtime.Call( method, Entity, default, this );
			return;
		}
		SetState( function, 0 );
		Runtime.RunHostThread( thread );
	}

	/// <summary>
	/// One game frame of the weapon and its holder: the player's weapon update (idPlayer, base gamex86.dll 0x10079ce0) and
	/// fire (0x10079120), then the weapon's script (UpdateScript 0x100a2470) and its animation's frame commands
	/// (idAnimatedEntity::UpdateAnimation 0x100230c0), in the order PresentWeapon (0x100a62b0) runs them.
	/// </summary>
	/// <param name="time">Game time of the frame in milliseconds.</param>
	/// <param name="input">The holder's input this frame.</param>
	/// <param name="first">The frame it was taken out: the player made it the current weapon this frame (and it was raised).</param>
	/// <returns>True when it's holstered for another weapon, which is to be taken out now in its place.</returns>
	public bool Tick( int time, WeaponInput input, bool first = false )
	{
		Time = time;
		if ( !IsLinked )
			return input.WantsSwitch;

		// The reload impulse, before the weapon update (PerformImpulse → idPlayer::Reload 0x10070cf0 → idWeapon::Reload
		// 0x100a1420): WEAPON_RELOAD for one run of the script.
		if ( input.Reload )
			Set( reload, true );

		// The player's torso runs before its weapon update (dhewm3's trace: the weapon's Fire on tic 180, Torso_Fire on 181,
		// which sees AI_WEAPON_FIRED from the shot before the next update clears it). Then the start of the weapon update:
		// the torso's AI_RELOAD (and ReloadWeapon), AI_WEAPON_FIRED cleared.
		Torso?.Update( time );
		Torso?.BeginWeaponFrame( time, Status == WeaponStatus.Reloading );

		if ( first )
		{
			// 0x1007a0a0: the new weapon's def taken, then Raise (0x100a13d0), which sets WEAPON_RAISEWEAPON.
			Set( raise, true );
		}
		else if ( input.InPda )
		{
			// With the PDA's screen open the player runs Weapon_GUI instead of the weapon update and fire (~0x1007a5bd), and
			// while it's the PDA that's open, not even its StopFiring and LowerWeapon: a switch asked for waits for the
			// screen to close. The script still runs (PresentWeapon), so the PDA's Idle sees inPDA turn false.
		}
		else if ( input.WantsSwitch )
		{
			// 0x10079f24: lowered while it's ready (IsReady, 0x1009f7d0: ready, out of ammo or reloading), every frame until
			// it's holstered; then (0x10079f80) the next weapon is taken out in the same frame.
			if ( IsReady )
				Set( lower, true );
			if ( Status == WeaponStatus.Holstered )
				return true;
		}
		else if ( Status == WeaponStatus.Holstered )
		{
			// 0x1007a0e3: holstered and still the one to hold: the best other weapon if it has nothing to fire (0x1009f920),
			// else raised again.
			if ( AmmoAvailable() == 0 )
				World.NextBestWeapon();
			else
				Set( raise, true );
		}

		// FireWeapon (0x10079120) while the button is down: only when it's ready, and the best other weapon instead when
		// there's nothing in the clip or to load (0x100791db..0x10079216); on release (0x1007a1a3), EndAttack.
		if ( input.InPda )
		{
			// Attack clicks the screen instead (Weapon_GUI).
		}
		else if ( input.Attack )
		{
			if ( IsReady )
			{
				if ( AmmoInClip() == 0 && AmmoAvailable() == 0 )
					World.NextBestWeapon();
				else
				{
					// 0x1007921d: AI_ATTACK_HELD on, then the attack begins.
					Torso?.AttackHeld( true );
					BeginAttack();
					// 0x10079259: the soul cube (the slot found by the name "weapon_soulcube", +0x1420) as the current weapon:
					// the HUD's "soulCubeNotReady" and SelectWeapon( previousWeapon, false ), every frame the button is held. Its
					// Fire plays out and ends holstered, and the previous weapon is taken out.
					if ( string.Equals( World.Definition, SoulCube, StringComparison.OrdinalIgnoreCase ) )
					{
						World.HudEvent( "soulCubeNotReady" );
						World.SelectPreviousWeapon();
					}
					// d3xp 0x1008A97A: the artifact (the slot found by "weapon_bloodstone_passive", +0x1DEC) as the current weapon,
					// with the first power carried (+0x1DF0), ready and still the one to hold: the previous weapon if there's one
					// other than it, else the best. Its Fire plays out (dhewm3 -game d3xp: fired on tic 1440, lowered on 1478).
					else if ( string.Equals( World.Definition, ArtifactPassive, StringComparison.OrdinalIgnoreCase )
						&& World.HasWeapon( ArtifactPowers[0] ) && Status == WeaponStatus.Ready
						&& string.Equals( World.IdealWeapon, World.Definition, StringComparison.OrdinalIgnoreCase ) )
					{
						var previous = World.PreviousWeapon;
						if ( previous.Length > 0 && !string.Equals( previous, ArtifactPassive, StringComparison.OrdinalIgnoreCase ) )
							World.SelectWeapon( previous );
						else
							World.NextBestWeapon();
					}
				}
			}
		}
		else if ( wasAttacking )
		{
			// 0x1007a1ac: AI_ATTACK_HELD off on release.
			Torso?.AttackHeld( false );
			EndAttack();
		}
		if ( !input.InPda )
			wasAttacking = input.Attack;

		UpdateScript();
		UpdateGui();
		ServiceAnims();

		// The end of PresentWeapon (0x100a685d): the hum is stopped every frame it isn't ready.
		if ( Status != WeaponStatus.Ready && HumSound is not null )
			World.StopSound( SoundChannel.Body );
		return false;
	}

	/// <summary>What UpdateGui last gave the GUI (what's available, what's in the clip), so it's written only when it changes.</summary>
	(int Available, int Clip)? guiAmmo;
	int guiGrabber = int.MinValue;

	/// <summary>Write the ammo to the GUI again on the next frame, as for a GUI made new (the weapon taken out again).</summary>
	public void ResetGui() => guiAmmo = null;

	/// <summary>
	/// idWeapon::UpdateGUI (base gamex86.dll 0x100a0d70), every frame after the script in PresentWeapon (0x100a646f): the
	/// ammo onto its GUI, unless it has none or is holstered. The game does it only for the local player's weapon (or the
	/// one a spectator follows, 0x100a0da3..0x100a0e0e), which is the only one running its script here. With
	/// <c>a</c> what's available (ammoAvailable, -1 for any) and <c>c</c> what's in the clip: for a &lt; 0 only
	/// <c>player_ammo</c> = ""; else <c>player_totalammo</c> = a − c, <c>player_ammo</c> = c (or "--" with no clip),
	/// <c>player_clips</c> = a / clipSize (or "--"), <c>player_allammo</c> = "c/a−c"; then <c>player_ammo_empty</c> = a == 0,
	/// <c>player_clip_empty</c> = c == 0 and <c>player_clip_low</c> = c ≤ the def's <c>lowAmmo</c>, as "1" or "0".
	/// </summary>
	void UpdateGui()
	{
		if ( Status == WeaponStatus.Holstered || !World.HasGui )
			return;
		int available = AmmoAvailable(), clip = World.Clip;
		var invariant = System.Globalization.CultureInfo.InvariantCulture;
		if ( World.ClipApart )
		{
			// d3xp 0x100B5F40: the same keys with what's available apart from the clip, so totalammo is it whole and allammo
			// "clip/available"; then player_ammo_count (HasAmmo of 1, 0x100B5010) and grabber_state (+0x1164) every frame.
			int state = World.GrabberState;
			if ( guiAmmo == (available, clip) && guiGrabber == state )
				return;
			guiAmmo = (available, clip);
			guiGrabber = state;
			int size = World.ClipSize;
			if ( available < 0 )
				World.SetGuiParm( "player_ammo", "" );
			else
			{
				World.SetGuiParm( "player_totalammo", available.ToString( invariant ) );
				World.SetGuiParm( "player_ammo", size != 0 ? clip.ToString( invariant ) : "--" );
				World.SetGuiParm( "player_clips", size != 0 ? (available / size).ToString( invariant ) : "--" );
				World.SetGuiParm( "player_allammo", $"{clip.ToString( invariant )}/{available.ToString( invariant )}" );
			}
			int low = (int)LeadingNumber( World.Key( "lowAmmo" ) ?? "0" );
			World.SetGuiParm( "player_ammo_empty", available == 0 ? "1" : "0" );
			World.SetGuiParm( "player_clip_empty", clip == 0 ? "1" : "0" );
			World.SetGuiParm( "player_clip_low", clip <= low ? "1" : "0" );
			World.SetGuiParm( "player_ammo_count", HasAmmo( 1 ).ToString( invariant ) );
			World.SetGuiParm( "grabber_state", state.ToString( invariant ) );
			return;
		}
		if ( guiAmmo == (available, clip) )
			return;
		guiAmmo = (available, clip);
		int clipSize = World.ClipSize;
		if ( available < 0 )
			World.SetGuiParm( "player_ammo", "" );
		else
		{
			World.SetGuiParm( "player_totalammo", (available - clip).ToString( invariant ) );
			World.SetGuiParm( "player_ammo", clipSize != 0 ? clip.ToString( invariant ) : "--" );
			World.SetGuiParm( "player_clips", clipSize != 0 ? (available / clipSize).ToString( invariant ) : "--" );
			World.SetGuiParm( "player_allammo", $"{clip.ToString( invariant )}/{(available - clip).ToString( invariant )}" );
		}
		int lowAmmo = (int)LeadingNumber( World.Key( "lowAmmo" ) ?? "0" );
		World.SetGuiParm( "player_ammo_empty", available == 0 ? "1" : "0" );
		World.SetGuiParm( "player_clip_empty", clip == 0 ? "1" : "0" );
		World.SetGuiParm( "player_clip_low", clip <= lowAmmo ? "1" : "0" );
	}

	/// <summary>IsReady (0x1009f7d0): ready, out of ammo or reloading.</summary>
	public bool IsReady => Status is WeaponStatus.Ready or WeaponStatus.OutOfAmmo or WeaponStatus.Reloading;

	/// <summary>
	/// BeginAttack (0x100a1580): unless it's out of ammo the attack time is noted; the hum stops when the attack starts;
	/// WEAPON_ATTACK set. It stays set while the button is held.
	/// </summary>
	void BeginAttack()
	{
		if ( Status != WeaponStatus.OutOfAmmo )
			AttackTime = Time;
		if ( IsLinked )
		{
			if ( !Get( attack ) && HumSound is not null )
				World.StopSound( SoundChannel.Body );
			Set( attack, true );
		}
	}

	/// <summary>EndAttack (0x100a15e0): WEAPON_ATTACK cleared and the hum started again.</summary>
	void EndAttack()
	{
		if ( !Get( attack ) )
			return;
		Set( attack, false );
		if ( HumSound is not null )
			World.StartSound( HumSound, SoundChannel.Body );
	}

	/// <summary>
	/// The weapon's <c>snd_hum</c>, which plays while it's ready and not firing (0x100a4c66). Looked up once: it's read every
	/// frame the weapon isn't ready, and looking it up makes a new string each time.
	/// </summary>
	string HumSound => humLooked ? hum : LookUpHum();

	string hum;
	bool humLooked;

	string LookUpHum()
	{
		humLooked = true;
		return hum = World.Key( "snd_hum" ) is { Length: > 0 } key ? key : null;
	}

	/// <summary>
	/// UpdateScript (0x100a2470): the state asked for is gone to, the thread run, and as long as it ends or asks for another
	/// state it's run again, up to 10 more times; then WEAPON_RELOAD is cleared. A state change starts the new state function
	/// in the same frame.
	/// </summary>
	void UpdateScript()
	{
		if ( !IsLinked )
			return;
		if ( idealState is not null )
			SetState( idealState, animBlendFrames );
		int count = 10;
		while ( (Runtime.RunHostThread( thread ) || idealState is not null) && count-- > 0 )
		{
			if ( idealState is not null )
				SetState( idealState, animBlendFrames );
		}
		Set( reload, false );
	}

	/// <summary>
	/// SetState (0x100a19c0): the thread starts the state function afresh (CallFunction with the stack cleared), the blend
	/// frames kept for its first animation, and nothing asked for any more.
	/// </summary>
	void SetState( string name, int blendFrames )
	{
		var function = Type.FindMethod( name );
		if ( function is null )
		{
			World.Warn( $"Can't find function '{name}' in object '{Type.Name}'" );
			idealState = null;
			return;
		}
		Runtime.SetFunction( thread, function, Entity );
		// A wait for the host's answer belonged to what the thread was running, which is dropped.
		damageAskedMs = -1;
		State = name;
		animBlendFrames = blendFrames;
		idealState = null;
		World.StateChanged( name );
	}

	/// <summary>
	/// The frame commands its animation has reached. Fitted to the dhewm3 traces (no disassembly of the animator's frame
	/// command walk): a command on frame F, (F-1)/rate seconds in, runs in the first frame after the animation's start whose
	/// time is that far in or further; never in the frame it started (the pistol's frame 1 fire sound came a frame after its
	/// fire state, its frame 7 raise sound 250 ms in exactly).
	/// </summary>
	void ServiceAnims()
	{
		if ( Anim is not { Commands.Count: > 0 } anim )
			return;
		int elapsed = Time - cycleStart;
		if ( Time - AnimStart <= 0 || elapsed < 0 )
			return;
		int length = AnimLength( anim );
		for ( int guard = 0; guard < 64; guard++ )
		{
			while ( nextCommand < anim.Commands.Count && CommandTime( anim, anim.Commands[nextCommand] ) <= elapsed )
				RunFrameCommand( anim.Commands[nextCommand++] );
			if ( !AnimCycles || length <= 0 || elapsed < length || Anim != anim )
				return;
			// Around again.
			cycleStart += length;
			elapsed -= length;
			nextCommand = 0;
		}
	}

	static float CommandTime( WeaponAnim anim, WeaponFrameCommand command ) => anim.Rate > 0 ? (command.Frame - 1) * 1000f / anim.Rate : 0;

	/// <summary>
	/// How long an animation plays, in whole milliseconds rounded up (idMD5Anim's length, base gamex86.dll 0x100cafc9:
	/// ((frames - 1) * 1000 + rate - 1) / rate).
	/// </summary>
	public static int AnimLength( WeaponAnim anim ) =>
		anim is null || anim.Rate <= 0 || anim.Frames <= 0 ? 0 : (int)(((anim.Frames - 1) * 1000 + (int)anim.Rate - 1) / (int)anim.Rate);

	void RunFrameCommand( WeaponFrameCommand command )
	{
		var name = command.Command;
		if ( name.StartsWith( "sound", StringComparison.OrdinalIgnoreCase ) )
		{
			World.StartSound( command.Argument, SoundChannel.FromCommand( name ) );
			return;
		}
		switch ( name.ToLowerInvariant() )
		{
			case "skin":
				World.SetSkin( command.Argument );
				return;
			case "object_call":
				// idGameLocal's frame command call (base gamex86.dll 0x100372f0): the function of the entity's script object, run at
				// once on the game's frame command thread (here a thread of its own that runs until it waits).
				if ( IsLinked && Type.FindMethod( command.Argument ?? "" ) is { } method )
					Runtime.Call( method, Entity, default, this );
				else
					World.Warn( $"Unknown function '{command.Argument}' called for frame command on entity '{Entity.Name}'" );
				return;
			case "call":
				// A global function with the entity as its one argument (the artifact's raise: call setShaderTime, doom_util's
				// setShaderTime( entity self ), which sets shader parm 4 to -time).
				if ( IsLinked && Runtime.Program.FindFunction( command.Argument?.Trim() ?? "" ) is { } function )
					Runtime.Call( function, null, [ScriptValue.FromEntity( Entity )], this );
				else
					World.Warn( $"Unknown function '{command.Argument}' called for frame command on entity '{Entity.Name}'" );
				return;
		}
		World.FrameCommand( name, command.Argument );
	}

	void PlayAnim( string name, bool cycle, ref ScriptCall c )
	{
		// playAnim / playCycle (0x100a2c30 / 0x100a2df0): blended in over the blend frames at 24 a second (integer ms), which
		// are then cleared; the done time is the end of the animation, or never for a cycle. An unknown animation warns and
		// counts as done.
		var anim = World.FindAnim( name );
		int blend = animBlendFrames * 1000 / 24;
		animBlendFrames = 0;
		if ( anim is null )
		{
			World.Warn( $"missing '{name}' animation on '{Entity.Name}' ({World.Definition})" );
			AnimEnd = 0;
			c.Return( 0f );
			return;
		}
		Anim = anim;
		AnimStart = Time;
		cycleStart = Time;
		AnimCycles = cycle;
		AnimEnd = cycle ? -1 : Time + AnimLength( anim );
		nextCommand = 0;
		World.AnimStarted( anim, Time, blend, cycle );
		c.Return( 0f );
	}

	/// <summary>animDone (0x100a2fb0): the done time less the blend frames (integer ms at 24 a second) has come.</summary>
	bool AnimDone( int blendFrames ) => AnimEnd - blendFrames * 1000 / 24 <= Time;

	// ---- Ammo, in the game's terms (idInventory::HasAmmo 0x1006d350, UseAmmo 0x1006d380).

	/// <summary>
	/// HasAmmo: how many uses of so much are carried; -1 (any) without an ammo type or for nothing. With the clip apart (d3xp
	/// 0x10079FD0, the same code over an inventory that doesn't count the clip) the clip isn't counted.
	/// </summary>
	int HasAmmo( int amount )
	{
		if ( !World.HasAmmoType || amount == 0 )
			return -1;
		int count = World.ClipApart ? Reserve : World.AmmoCount;
		return count < 0 ? -1 : count / amount;
	}

	/// <summary>What the inventory holds of its ammo type apart from the clip (the game's count, with the clip apart).</summary>
	int Reserve => World.AmmoCount - Math.Max( World.Clip, 0 );

	/// <summary>
	/// idWeapon::AmmoAvailable (base 0x1009f920, d3xp 0x100B4F80), which the player's fire and weapon update ask: uses of the ammo
	/// it needs in the inventory, which with the clip apart is without the clip.
	/// </summary>
	public int AmmoAvailable() => HasAmmo( World.AmmoRequired );

	/// <summary>
	/// The script's <c>ammoAvailable</c> (base 0x1009fac0): the same as <see cref="AmmoAvailable"/>; with the clip apart (d3xp
	/// 0x100B5190) the clip is added.
	/// </summary>
	int ScriptAmmoAvailable() => World.ClipApart ? AmmoAvailable() + World.Clip : AmmoAvailable();

	/// <summary>
	/// idInventory::UseAmmo with the clip apart (d3xp 0x1007A000): false if what's carried isn't one use of so much (unless there's
	/// no type or no amount), else so much less is carried (none for an inventory that counts nothing).
	/// </summary>
	bool UseReserve( int amount )
	{
		if ( !World.HasAmmoType )
			return true;
		int reserve = Reserve;
		if ( amount != 0 && reserve >= 0 && reserve / amount == 0 )
			return false;
		if ( reserve >= 0 )
			World.SetAmmo( reserve - amount + Math.Max( World.Clip, 0 ), Math.Max( World.Clip, 0 ) );
		return true;
	}

	/// <summary>With the clip apart, set the clip and leave what's carried as it is.</summary>
	void SetClip( int clip ) => World.SetAmmo( Reserve + clip, clip );

	/// <summary>ammoInClip (0x1009faa0).</summary>
	public int AmmoInClip() => World.Clip;

	/// <summary>UseAmmo: takes so much from what's carried, unless there isn't that much.</summary>
	bool UseInventory( int count, int amount )
	{
		if ( !World.HasAmmoType || amount <= 0 )
			return true;
		if ( count >= 0 && count / amount == 0 )
			return false;
		return true;
	}

	/// <summary>
	/// What a shot or <c>useAmmo</c> spends: from what's carried (unless there isn't that much) and from the clip, if it has
	/// one and needs ammo, by the same amount, at least 0 left (useAmmo 0x1009f9c0; launchProjectiles 0x100a693a).
	/// </summary>
	void Spend( int inventoryAmount, int clipAmount )
	{
		if ( !World.HasAmmoType )
			return;
		int count = World.AmmoCount, clip = World.Clip;
		if ( UseInventory( count, inventoryAmount ) && count >= 0 )
			count -= inventoryAmount;
		if ( World.ClipSize != 0 && World.AmmoRequired != 0 )
			clip = Math.Max( 0, clip - clipAmount );
		World.SetAmmo( count, clip );
	}

	bool IScriptEventHandler.TryCall( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// The weapon's event table (base gamex86.dll 0x101e41f8), each handler's address with it.
			case "getOwner": // 0x1009f9a0
				c.Return( Owner );
				return true;
			case "weaponState": // 0x100a2a40
			{
				var name = c.String( 0 );
				if ( Type.FindMethod( name ) is null )
					World.Warn( $"Can't find function '{name}' in object '{Type.Name}'" );
				idealState = name;
				animBlendFrames = (int)c.Float( 1 );
				ScriptRuntime.Halt( c.Thread );
				return true;
			}
			case "weaponReady": // 0x100a2ac0: the hum starts too
				Status = WeaponStatus.Ready;
				Set( raise, false );
				if ( HumSound is not null )
					World.StartSound( HumSound, SoundChannel.Body );
				return true;
			case "weaponOutOfAmmo": // 0x100a2b00
				Status = WeaponStatus.OutOfAmmo;
				Set( raise, false );
				return true;
			case "weaponReloading": // 0x1009f9b0
				Status = WeaponStatus.Reloading;
				return true;
			case "weaponHolstered": // 0x100a2b30
				Status = WeaponStatus.Holstered;
				Set( lower, false );
				return true;
			case "weaponRising": // 0x100a2b60, and the owner's RaiseWeapon (0x1006D4C0)
				Status = WeaponStatus.Rising;
				Set( lower, false );
				Torso?.RaiseWeapon();
				return true;
			case "weaponLowering": // 0x100a2b90, and the owner's LowerWeapon (0x1006D4A0)
				Status = WeaponStatus.Lowering;
				Set( raise, false );
				Torso?.LowerWeapon();
				return true;
			case "useAmmo": // 0x1009f9c0: powerAmmo spends the amount itself, else the amount times what a shot needs
			{
				int amount = (int)c.Float( 0 );
				int spent = World.PowerAmmo ? amount : World.AmmoRequired * amount;
				if ( World.ClipApart )
				{
					// d3xp 0x100B5060: from the inventory, then from the clip by the same, at least 0 left.
					UseReserve( spent );
					if ( World.ClipSize != 0 && World.AmmoRequired != 0 )
						SetClip( Math.Max( 0, World.Clip - spent ) );
					return true;
				}
				Spend( spent, spent );
				return true;
			}
			case "addToClip": // 0x1009fa40: up to the clip's size and to what's carried
			{
				if ( World.ClipApart )
				{
					// d3xp 0x100B50E0: up to the clip's size and to what was in it plus the inventory's uses, then what went
					// in taken from the inventory.
					if ( !World.HasAmmoType )
						return true;
					int old = Math.Max( World.Clip, 0 );
					int filled = Math.Min( old + (int)c.Float( 0 ), World.ClipSize );
					filled = Math.Min( filled, HasAmmo( World.AmmoRequired ) + old );
					World.SetAmmo( Reserve - (filled - old) + filled, filled );
					return true;
				}
				if ( !World.HasAmmoType && World.ClipSize == 0 )
					return true;
				int clip = Math.Min( World.Clip + (int)c.Float( 0 ), World.ClipSize );
				int available = HasAmmo( World.AmmoRequired );
				if ( clip > available )
					clip = available;
				World.SetAmmo( World.AmmoCount, clip );
				return true;
			}
			case "ammoInClip":
				c.Return( (float)AmmoInClip() );
				return true;
			case "ammoAvailable":
				c.Return( (float)ScriptAmmoAvailable() );
				return true;
			case "totalAmmoCount": // 0x1009fb00
				c.Return( (float)HasAmmo( 1 ) );
				return true;
			case "clipSize": // 0x1009fb30
				c.Return( (float)World.ClipSize );
				return true;
			case "playAnim":
				PlayAnim( c.String( 1 ), false, ref c );
				return true;
			case "playCycle":
				PlayAnim( c.String( 1 ), true, ref c );
				return true;
			case "animDone":
				c.Return( AnimDone( (int)c.Float( 1 ) ) );
				return true;
			case "setBlendFrames": // 0x1009fb90
				animBlendFrames = (int)c.Float( 1 );
				return true;
			case "getBlendFrames": // 0x1009fba0
				c.Return( (float)animBlendFrames );
				return true;
			case "nextWeapon": // 0x1009fbb0: the owner's NextBestWeapon
				World.NextBestWeapon();
				return true;
			case "setSkin":
				World.SetSkin( c.String( 0 ) );
				return true;
			case "flashlight":
				World.Flashlight( c.Float( 0 ) != 0 );
				return true;
			case "getLightParm": // 0x1009fbc0
			{
				int parm = (int)c.Float( 0 );
				c.Return( parm is >= 0 and < 12 ? lightParms[parm] : 0f );
				return true;
			}
			case "setLightParm": // 0x1009fc00: the muzzle flash's parm (and the world's)
			{
				int parm = (int)c.Float( 0 );
				if ( parm is >= 0 and < 12 )
				{
					lightParms[parm] = c.Float( 1 );
					World.SetLightParm( parm, c.Float( 1 ) );
				}
				return true;
			}
			case "setLightParms": // 0x1009fc50
				for ( int i = 0; i < 4; i++ )
				{
					lightParms[i] = c.Float( i );
					World.SetLightParm( i, c.Float( i ) );
				}
				return true;
			case "setShaderParm":
				World.SetShaderParm( (int)c.Float( 0 ), c.Float( 1 ) );
				return true;
			case "setColor":
				World.SetShaderParm( 0, c.Float( 0 ) );
				World.SetShaderParm( 1, c.Float( 1 ) );
				World.SetShaderParm( 2, c.Float( 2 ) );
				return true;
			// idEntity's (0x1001cb40 and 0x1001cbc0, "%f"), on the weapon's own GUIs.
			case "setGuiParm":
				World.SetGuiParm( c.String( 0 ), c.String( 1 ) );
				return true;
			case "setGuiFloat":
				World.SetGuiParm( c.String( 0 ), c.Float( 1 ).ToString( "F6", System.Globalization.CultureInfo.InvariantCulture ) );
				return true;
			case "launchProjectiles":
				LaunchProjectiles( (int)c.Float( 0 ), c.Float( 1 ), c.Float( 2 ), c.Float( 3 ), c.Float( 4 ) );
				return true;
			// d3xp's additions to the weapon's event table (d3xp gamex86.dll 0x102068C8..0x10206A38).
			case "launchProjectilesEllipse": // 0x100BAFD0
				LaunchProjectilesEllipse( (int)c.Float( 0 ), c.Float( 1 ), c.Float( 2 ), c.Float( 3 ), c.Float( 4 ) );
				return true;
			case "launchPowerup": // 0x100BB870
			{
				// With useAmmo: nothing unless what's carried is a use (HasAmmo of ammoRequired), then that use taken from the
				// inventory (0x1007A000); then the shot parms, the muzzle flash unless the weapon's is off, and the owner given it.
				if ( c.Float( 2 ) != 0 && World.HasAmmoType )
				{
					if ( HasAmmo( World.AmmoRequired ) == 0 )
						return true;
					if ( World.ClipApart )
						UseReserve( World.AmmoRequired );
					else
						Spend( World.AmmoRequired, 0 );
				}
				World.LaunchPowerup( c.String( 0 ), c.Float( 1 ) );
				return true;
			}
			case "startWeaponSmoke": // 0x100B5450
			case "stopWeaponSmoke": // 0x100B5460
				World.WeaponSmoke( c.Name == "startWeaponSmoke" );
				return true;
			case "startWeaponParticle": // 0x100BC720
			case "stopWeaponParticle": // 0x100BC7F0
				World.WeaponParticle( c.String( 0 ), c.Name == "startWeaponParticle" );
				return true;
			case "startWeaponLight": // 0x100BC8B0
			case "stopWeaponLight": // 0x100BC940
				World.WeaponLight( c.String( 0 ), c.Name == "startWeaponLight" );
				return true;
			case "grabber": // 0x100B5390: +0x1164 = on ? 0 : -1
				World.Grabber( c.Float( 0 ) != 0 );
				return true;
			case "grabberHasTarget": // 0x100B53B0: +0x1164
				c.Return( (float)World.GrabberState );
				return true;
			case "grabberGrabDistance": // 0x100B53C0: the grabber's drag distance (+0x3C0 of idGrabber, 384 at first)
				World.GrabberDistance( c.Float( 0 ) );
				return true;
			case "createProjectile": // 0x1009fcb0: the projectile made now, hidden and held, which the next launch throws
				heldProjectile = new ScriptEntity( $"{Entity.Name}_projectile", new ProjectileEvents( this ) );
				c.Return( heldProjectile );
				return true;
			case "melee":
				// The owner's fire feedback (0x10070400, from 0x100a5b5d), then the swing.
				Torso?.WeaponFired();
				c.Return( World.Melee() );
				return true;
			case "getWorldModel": // 0x100a3100
				worldModel ??= new ScriptEntity( $"{Entity.Name}_worldmodel", new WorldModelEvents( this ) );
				c.Return( worldModel );
				return true;
			case "getJointHandle":
				c.Return( (float)JointHandle( c.String( 0 ) ) );
				return true;
			case "setJointAngle":
				World.SetJointAngles( false, JointName( (int)c.Float( 0 ) ), c.Vector( 2 ) );
				return true;
			case "allowDrop": // 0x1009fd30
				AllowDrop = c.Float( 0 ) != 0;
				return true;
			case "autoReload": // 0x100a2bc0: the owner's ui_autoReload
				c.Return( World.AutoReload );
				return true;
			case "netReload": // 0x1009fb50 / 0x1009fb70: an event to clients, sent by a server only. Not needed here (the
			case "netEndReload": // owner runs the script; nobody runs the clients' path).
				return true;
			case "isInvisible": // 0x1009fd50: the owner's invisibility powerup
				c.Return( World.IsInvisible );
				return true;
			case "ejectBrass": // 0x100a3140, the same function the delay after a shot runs (no base-game script calls it)
				World.EjectBrass();
				return true;
			case "startSound":
				World.StartSound( c.String( 0 ), (int)c.Float( 1 ) );
				c.Return( 0f );
				return true;
			case "stopSound":
				World.StopSound( (int)c.Float( 0 ) );
				return true;
			case "getKey":
				c.Return( World.Key( c.String( 0 ) ) ?? "" );
				return true;
			case "getFloatKey":
				c.Return( LeadingNumber( World.Key( c.String( 0 ) ) ) );
				return true;
			case "getIntKey":
				c.Return( (float)(int)LeadingNumber( World.Key( c.String( 0 ) ) ) );
				return true;
			case "getOrigin":
			case "getWorldOrigin":
				c.Return( World.Origin );
				return true;
		}
		return false;
	}

	readonly float[] lightParms = [1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0];

	/// <summary>
	/// launchProjectiles (0x100a68c0): nothing without ammo to use or with an empty clip; powerAmmo spends the damage power
	/// rounded down plus one, at most what's in the clip, else what a shot needs; then the projectiles.
	/// </summary>
	void LaunchProjectiles( int count, float spread, float fuseOffset, float launchPower, float damagePower )
	{
		if ( World.ClipApart )
		{
			if ( !SpendShot( ref damagePower, World.PowerAmmo ) )
				return;
		}
		else if ( World.HasAmmoType )
		{
			if ( HasAmmo( World.AmmoRequired ) == 0 )
				return;
			if ( World.ClipSize != 0 && World.Clip <= 0 )
				return;
			int amount = World.AmmoRequired;
			if ( World.PowerAmmo )
			{
				damagePower = (int)damagePower + 1;
				if ( damagePower > World.Clip )
					damagePower = World.Clip;
				amount = (int)damagePower;
			}
			Spend( amount, World.PowerAmmo ? amount : 1 );
		}
		heldProjectile = null;
		// The owner's fire feedback (0x10070400, from 0x100a74b7): AI_WEAPON_FIRED for the torso.
		Torso?.WeaponFired();
		World.LaunchProjectiles( count, spread, fuseOffset, launchPower, damagePower );
	}

	/// <summary>
	/// What a shot spends with the clip apart (d3xp launchProjectiles 0x100BA41F..0x100BA51D, launchProjectilesEllipse
	/// 0x100BB03B..0x100BB0B6): HasAmmo is asked and its answer dropped, so only an empty clip stops it; powerAmmo makes the damage
	/// power its whole part plus one, at most what's in the clip; without a clip the inventory pays (what a shot needs, or that
	/// power), its refusal ignored; with one the clip loses what a shot needs (or the power), not one as base's does. False when
	/// nothing is launched.
	/// </summary>
	bool SpendShot( ref float damagePower, bool powerAmmo )
	{
		if ( !World.HasAmmoType )
			return true;
		int clipSize = World.ClipSize, clip = Math.Max( World.Clip, 0 );
		if ( clipSize != 0 && clip <= 0 )
			return false;
		if ( powerAmmo )
		{
			damagePower = (int)damagePower + 1;
			if ( damagePower > clip )
				damagePower = clip;
		}
		if ( clipSize == 0 )
			UseReserve( powerAmmo ? (int)damagePower : World.AmmoRequired );
		else if ( World.AmmoRequired != 0 )
			SetClip( (int)(clip - (powerAmmo ? damagePower : World.AmmoRequired)) );
		return true;
	}

	/// <summary>
	/// launchProjectilesEllipse (d3xp 0x100BAFD0): spends as launchProjectiles does without powerAmmo, then launches with the
	/// script's power as the launch power and a damage power of 1 (0x100BB7C7..0x100BB7F4).
	/// </summary>
	void LaunchProjectilesEllipse( int count, float spreadA, float spreadB, float fuseOffset, float launchPower )
	{
		float unused = 1;
		if ( !SpendShot( ref unused, false ) )
			return;
		heldProjectile = null;
		Torso?.WeaponFired();
		World.LaunchProjectilesEllipse( count, spreadA, spreadB, fuseOffset, launchPower );
	}

	int JointHandle( string name )
	{
		if ( string.IsNullOrEmpty( name ) )
			return -1;
		int index = joints.IndexOf( name );
		if ( index < 0 )
		{
			joints.Add( name );
			index = joints.Count - 1;
		}
		return index;
	}

	string JointName( int handle ) => handle >= 0 && handle < joints.Count ? joints[handle] : null;

	static float LeadingNumber( string text )
	{
		text = text?.Trim() ?? "";
		int end = 0;
		while ( end < text.Length && (char.IsAsciiDigit( text[end] ) || text[end] is '.' or '-' or '+' or 'e' or 'E') )
			end++;
		while ( end > 0 && !float.TryParse( text[..end], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _ ) )
			end--;
		return end > 0 && float.TryParse( text[..end], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value ) ? value : 0;
	}

	/// <summary>The soul cube's entityDef, which the player's FireWeapon looks for by name.</summary>
	public const string SoulCube = "weapon_soulcube";

	/// <summary>Resurrection of Evil's artifact and its three powers, which map scripts give (d3xp 0x10095E7F..0x10095EB5).</summary>
	public const string ArtifactPassive = "weapon_bloodstone_passive";
	public static readonly string[] ArtifactPowers = ["weapon_bloodstone_active1", "weapon_bloodstone_active2", "weapon_bloodstone_active3"];

	/// <summary>
	/// The <c>sys.</c> events weapon scripts call that need the world: <c>radiusDamage</c> from the weapon (the grenade in
	/// the hand, the BFG's overcharge) and <c>sys.spawn</c> (their explosion entities), which goes to the weapon's world
	/// (<see cref="IWeaponWorld.Spawn"/>: on the host, from whichever machine runs the script) rather than making a map
	/// entity on that machine.
	/// </summary>
	public static void AddSystemNatives( ScriptRuntime runtime )
	{
		// idThread::Event_SpawnEntity (0x101411a0): the calling thread's spawn args with "classname" set, spawned, then
		// cleared whatever happened. The weapon's world makes it (on the host, see Doom3Weapon.Spawn.cs).
		runtime.SetSystemNative( "spawn", static ( ref ScriptCall c ) =>
		{
			var args = c.Thread.SpawnArgs;
			args["classname"] = c.String( 0 );
			ScriptEntity made = null;
			if ( c.Thread.Owner is WeaponScript weapon && weapon.World.Spawn( new Dictionary<string, string>( args, StringComparer.OrdinalIgnoreCase ) ) is { } handler )
				made = new ScriptEntity( $"{c.String( 0 )}_spawned", handler );
			args.Clear();
			c.Return( made );
		} );
		// The game applies it at once on the machine that runs the script, so the in-hand grenade's ("this should kill us")
		// has killed the holder, and OwnerDied has run, before the script's next instruction (dhewm3 `review2\g1dh`: the
		// server's player and a client's player that cooked a grenade 3 s both die on the explosion's tic with no other
		// grenade). A client's weapon asks the host, so its thread waits for the answer: without the wait, the grenade's Fire
		// goes back to Idle and, the button still held, makes a new grenade, which the death arriving 2 tics later drops live.
		runtime.SetSystemNative( "radiusDamage", static ( ref ScriptCall c ) =>
		{
			if ( c.Entity( 1 )?.Handler is WeaponScript weapon && weapon.World.RadiusDamage( c.String( 4 ) ) )
				weapon.AwaitDamage( c.Thread );
		} );
	}

	/// <summary>The player's events that weapon scripts call on their owner.</summary>
	sealed class OwnerEvents : IScriptEventHandler
	{
		readonly WeaponScript weapon;

		public OwnerEvents( WeaponScript weapon ) => this.weapon = weapon;

		public string Kind => "idPlayer";

		public bool TryCall( ref ScriptCall c )
		{
			switch ( c.Name )
			{
				case "getViewAngles":
					c.Return( weapon.World.ViewAngles );
					return true;
				case "getIdealWeapon":
					c.Return( weapon.World.IdealWeapon ?? "" );
					return true;
				case "getCurrentWeapon":
					c.Return( weapon.World.Definition ?? "" );
					return true;
				case "getPreviousWeapon":
					c.Return( weapon.World.PreviousWeapon ?? "" );
					return true;
				case "selectWeapon":
					weapon.World.SelectWeapon( c.String( 0 ) );
					return true;
				case "openPDA": // 0x1007c2e0
					weapon.World.TogglePda();
					return true;
				case "inPDA": // 0x1006dad0
					c.Return( weapon.World.InPda ? 1f : 0f );
					return true;
				case "getWeaponEntity":
					c.Return( weapon.Entity );
					return true;
				case "getButtons":
					c.Return( weapon.wasAttacking ? 1f : 0f );
					return true;
				case "weaponAvailable": // d3xp 0x1008A120
					c.Return( weapon.World.HasWeapon( c.String( 0 ) ) ? 1f : 0f );
					return true;
				case "isPowerupActive": // d3xp 0x1007A870
					c.Return( weapon.World.IsPowerupActive( (int)c.Float( 0 ) ) ? 1f : 0f );
					return true;
			}
			// The player's own script (its torso) calls the actor's animation events.
			return weapon.Torso?.TryCall( ref c ) ?? false;
		}
	}

	/// <summary>The projectile held in the hand (the grenade): its sounds; showing, unbinding and removing it change nothing here.</summary>
	sealed class ProjectileEvents : IScriptEventHandler
	{
		readonly WeaponScript weapon;

		public ProjectileEvents( WeaponScript weapon ) => this.weapon = weapon;

		public string Kind => "idProjectile";

		public bool TryCall( ref ScriptCall c )
		{
			switch ( c.Name )
			{
				case "startSound":
					weapon.World.StartProjectileSound( c.String( 0 ), (int)c.Float( 1 ) );
					c.Return( 0f );
					return true;
				case "show":
				case "hide":
				case "unbind":
					return true;
				case "remove":
					c.Target.IsRemoved = true;
					if ( weapon.heldProjectile == c.Target )
						weapon.heldProjectile = null;
					return true;
			}
			return false;
		}
	}

	/// <summary>The model held in third person: its joints (the chaingun's barrels).</summary>
	sealed class WorldModelEvents : IScriptEventHandler
	{
		readonly WeaponScript weapon;

		public WorldModelEvents( WeaponScript weapon ) => this.weapon = weapon;

		public string Kind => "idAnimatedEntity";

		public bool TryCall( ref ScriptCall c )
		{
			switch ( c.Name )
			{
				case "getJointHandle":
					c.Return( (float)weapon.JointHandle( c.String( 0 ) ) );
					return true;
				case "setJointAngle":
					weapon.World.SetJointAngles( true, weapon.JointName( (int)c.Float( 0 ) ), c.Vector( 2 ) );
					return true;
			}
			return false;
		}
	}
}

/// <summary>The game's sound channels (doom_defs.script's <c>SND_CHANNEL_*</c>).</summary>
public static class SoundChannel
{
	public const int Any = 0, Voice = 1, Voice2 = 2, Body = 3, Body2 = 4, Body3 = 5, Weapon = 6, Item = 7, Heart = 8, Pda = 9, Demonic = 10;

	static readonly string[] names = ["any", "voice", "voice2", "body", "body2", "body3", "weapon", "item", "heart", "pda", "demonic"];

	public static string Name( int channel ) => channel >= 0 && channel < names.Length ? names[channel] : channel.ToString();

	/// <summary>The channel of a sound frame command: <c>sound</c> is any, <c>sound_weapon</c> the weapon's, and so on.</summary>
	public static int FromCommand( string command )
	{
		var name = command.Length > "sound".Length ? command["sound".Length..].TrimStart( '_' ).ToLowerInvariant() : "any";
		int index = Array.IndexOf( names, name );
		return index < 0 ? Any : index;
	}
}
