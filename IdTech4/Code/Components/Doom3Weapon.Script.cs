using IdTech4.Formats;
using IdTech4.Weapons;

namespace IdTech4;

/// <summary>
/// A player's Doom 3 weapon runs its own script object (<c>weapon_scriptobject</c>) on the script VM, through a
/// <see cref="WeaponScript"/>, at the game's 60 frames a second on <see cref="Doom3ScriptSystem"/>'s weapon clock.
/// </summary>
/// <remarks>
/// <para>Who runs it: the machine that controls the weapon (its owner), for responsiveness. Ammo spent and loaded goes to
/// the host (the clip and reserve are the host's), projectiles and damage are the host's through RPCs, and sounds, the
/// muzzle flash and the flashlight are broadcast. Other machines don't run the script.</para>
/// <para>Switching: Sandbox's inventory asks the active weapon first (<see cref="OnHolstering"/>). A voluntary switch is
/// refused while the script lowers the weapon (<c>WEAPON_LOWERWEAPON</c>), and done once it reports it's holstered, as
/// the game takes out the next weapon the frame after (idPlayer::UpdateWeapon, base gamex86.dll 0x10079f80). Forced
/// switches (death, drop, removal) skip that and just end the script.</para>
/// </remarks>
public sealed partial class Doom3Weapon : IWeaponWorld
{
	WeaponScript script;

	/// <summary>Taken out and waiting for its first game frame, which makes its script object and raises it.</summary>
	bool needsConstruct;

	/// <summary>Registered with the scene's weapon clock.</summary>
	bool ticking;

	/// <summary>The weapon (or nothing) to switch to once this one is holstered: the game's ideal weapon.</summary>
	BaseInventoryItem switchTarget;
	bool switchPending;

	/// <summary>Let the next holster through: the script has put it away.</summary>
	bool allowHolster;

	/// <summary>Whether it has been taken out on this machine (its owner's) before.</summary>
	bool raisedBefore;

	/// <summary>The same for the host, which saves it.</summary>
	[Sync] public bool WasRaised { get; set; }

	/// <summary>
	/// Set by the host on a weapon that a loaded save gave back and that had been taken out before: its clip is what was
	/// saved, so <see cref="TopUpNewClip"/> leaves it.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public bool KeepsClip { get; set; }

	/// <summary>
	/// <see cref="PutAway"/> has run since it was last taken out or enabled: the engine's inventory disables the old item
	/// (OnDisabled) before it tells it it's holstered (OnHolstered), both for the same switch.
	/// </summary>
	bool putAway;

	/// <summary>
	/// Its script's <c>destroy</c> is running: the sounds it starts are traced but not played. The game frees the weapon's
	/// sound emitter right after destroy, which stops them in the tic they start (see <see cref="PutAway"/>).
	/// </summary>
	bool destroying;

	readonly HashSet<string> warned = [];

	/// <summary>
	/// Game frames since it was switched away from while holstered, until the inventory takes it out of the hands (on a
	/// client the active item's change lands a frame or two later); -1 when it isn't. It does nothing meanwhile, so it isn't
	/// raised again, and after a second it carries on (the switch was refused).
	/// </summary>
	int switchedFrames = -1;

	/// <summary>Input seen since the last game frame (render frames latch it; game frames take it).</summary>
	bool attackDown, attackPressed, reloadPressed;

	/// <summary>Scripted input for traces (see <see cref="Doom3WeaponTrace"/>): replaces the real input while set.</summary>
	internal (bool Attack, bool Reload)? DebugInput { get; set; }

	/// <summary>For tests (see <see cref="Doom3WeaponTrace.Describe"/>): what its script is doing and its ammo, on this machine.</summary>
	internal string DebugState => $"{Definition} active={IsActive} script={(script?.IsLinked == true ? $"{script.State}/{script.Status}" : "none")} clip={Clip1} reserve={Ammo1Pool} pending={switchPending} light={flashlightIntensity}";

	[ConCmd( "doom3_weapon_trace", Help = "Play a doom3-weapon-capture trace file on the local player's Doom 3 weapons and write timeline.jsonl, both in the data folder: doom3_weapon_trace <trace file> <output folder>" )]
	static void StartTraceCommand( string traceFile, string outputFolder ) => Doom3WeaponTrace.Start( traceFile, outputFolder );

	[ConCmd( "doom3_weapon_trace_stop", Help = "Stop the running Doom 3 weapon trace" )]
	static void StopTraceCommand() => Doom3WeaponTrace.Stop();

	/// <summary>
	/// A client's weapon trace: its start and gives, done by the host on that client's inventory. Only with cheats on on the
	/// host (<c>sv_cheats 1</c>), as it gives any weapon and ammo or takes them all away: a static RPC takes any caller (the
	/// engine's OwnerOnly means host-only for statics, Rpc.StaticRpc.cs HasStaticPermission), and the host can't see whether
	/// the client really runs a trace. Traces are a test tool, so the gate is the test setting the engine already has.
	/// </summary>
	[Rpc.Host]
	internal static void HostTraceAction( string mountIdent, string action, string argument )
	{
		var caller = Rpc.Caller;
		if ( caller is not null && !caller.IsHost && !Application.CheatsEnabled )
		{
			Log.Warning( $"doom3_weapon_trace: {caller.DisplayName}'s trace {action} refused: cheats are off on the host (sv_cheats 1)" );
			return;
		}
		Doom3WeaponTrace.DoClientAction( caller, mountIdent, action, argument );
	}

	/// <summary>
	/// From the host: a global that map scripts write and weapon scripts read (<c>global_flashlight_intensity</c>), for the
	/// weapon runtimes on every machine (see <c>Doom3ScriptSystem.SendSharedGlobals</c>).
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastSharedGlobal( string mount, int index, float value ) =>
		Doom3ScriptSystem.Current?.ReceiveSharedGlobal( mount, index, value );

	/// <summary>The script, while it runs on this machine.</summary>
	internal WeaponScript Script => script;

	/// <summary>Whether this machine runs its script: it's held by a player and controlled here.</summary>
	bool RunsScript => !IsProxy && Holder is PlayerController && Weapon is not null;

	protected override void OnControl()
	{
		attackDown = Input.Down( "attack1" );
		attackPressed |= Input.Pressed( "attack1" );
		reloadPressed |= Input.Pressed( "reload" );
	}

	protected override void OnEquipped()
	{
		putAway = false;
		playing = null;
		ownerDiedRun = false;
		switchedFrames = -1;
		switchPending = false;
		switchTarget = null;
		base.OnEquipped();
		WatchSwitches();
		if ( RunsScript && !raisedBefore )
		{
			raisedBefore = true;
			WasRaised = true;
			if ( !KeepsClip )
				TopUpNewClip();
		}
		if ( RunsScript && Doom3ScriptSystem.Get( Scene ) is { } system )
		{
			needsConstruct = true;
			ticking = true;
			system.AddWeapon( this );
		}
	}

	/// <summary>
	/// A weapon taken out for the first time has its clip filled from what's carried: dhewm3 (base and -game d3xp) raises
	/// a shotgun given with 4 + 4 shells with 8 in the clip, and the double-barrel given and then ammo with 2. The mount
	/// fills the clip when the weapon is added, from what came with it only, so the rest goes in here.
	/// </summary>
	void TopUpNewClip()
	{
		if ( !UsesPrimaryClip || PrimaryAmmoType is null )
			return;
		int clip = Math.Max( AmmoInClip, 0 );
		int fill = Math.Min( ClipMaxSize, clip + Ammo1Pool );
		if ( fill > clip )
			SetAmmo( AmmoCount, fill );
	}

	/// <summary>
	/// Its script's end when it's put away or disabled, once per time out, in the game's order: OwnerDied first if its
	/// holder died (Doom3Weapon.Death.cs), then what its channels play stops, a grabbed object is let go, and its script's
	/// <c>destroy</c> runs. dhewm3 (`review1\d3\saw`, chainsaw switched to the pistol): at the switch the putaway
	/// animation's sound (channel 6) is stopped, then destroy's <c>snd_putaway</c> starts on channel 7 and is freed in the
	/// same tic (<c>snd_freed</c>, immediate), so it's never heard; here what destroy starts is traced and not played
	/// (see <see cref="destroying"/>).
	/// </summary>
	void PutAway()
	{
		if ( putAway )
			return;
		putAway = true;
		CheckOwnerDied();
		StopAllSounds();
		ClosePda();
		if ( grabbing )
			EndGrab( false );
		grabberState = -1;
		StopScript();
		ReleaseHold();
		ReleaseWorldAnim();
	}

	protected override void OnHolstered()
	{
		PutAway();
		flashlightOn = false;
		ClearWeaponFx();
		base.OnHolstered();
	}

	protected override void OnDisabled()
	{
		PutAway();
		// Casings still to come are dropped: OnUpdate stops while it's put away, and they'd come out when it's taken out again
		brassPending = 0;
		if ( flashlight.IsValid() ) flashlight.Enabled = false;
		if ( flash.IsValid() ) flash.Enabled = false;
		if ( flashRecord.IsValid() ) flashRecord.Enabled = false;
		ClearWeaponFx();
		flashOn = false;
		base.OnDisabled();
	}

	protected override void OnAwake()
	{
		base.OnAwake();
		Doom3EntitySync.Get( Scene )?.WeaponMade( this );
	}

	/// <summary>Enabled again while it's still the active item: its script starts over, raising it.</summary>
	protected override void OnEnabled()
	{
		putAway = false;
		base.OnEnabled();
		if ( IsArtifact )
			Doom3Powers.Get( Scene )?.AddArtifact( this );
		if ( !ticking && IsActive && RunsScript && Doom3ScriptSystem.Get( Scene ) is { } system )
		{
			needsConstruct = true;
			ticking = true;
			system.AddWeapon( this );
		}
	}

	/// <summary>
	/// Its world model hangs on the holder's hand bone, not under it, so it would outlive it: a machine that sees it destroyed
	/// without being told it was put away first (a late joiner, when the host dropped the active weapon: the host's chaingun
	/// stayed in its hand next to the rocket launcher) is left with it unless it goes here.
	/// </summary>
	protected override void OnDestroy()
	{
		Doom3EntitySync.Get( Scene )?.WeaponGone( this );
		CheckOwnerDied();
		StopPowerupSounds();
		Doom3Powers.Get( Scene )?.RemoveArtifact( this );
		ClosePda();
		UnwatchSwitches();
		StopScript();
		ReleaseHold();
		DestroyWorldModel();
		ClearWeaponFx();
		// What the host held for it gets its gravity back.
		if ( Networking.IsHost && GrabbedObject.IsValid() )
			LetGoOnHost( false, default );
		base.OnDestroy();
	}

	/// <summary>Its script ends (its <c>destroy</c> runs), as when the game puts a weapon away for another or removes it.</summary>
	void StopScript()
	{
		if ( ticking )
		{
			ticking = false;
			Doom3ScriptSystem.Get( Scene )?.RemoveWeapon( this );
		}
		needsConstruct = false;
		switchPending = false;
		switchTarget = null;
		destroying = true;
		try
		{
			script?.Destruct();
		}
		finally
		{
			destroying = false;
		}
	}

	/// <summary>
	/// One game frame on the weapon clock (see <see cref="Doom3ScriptSystem"/>): the input since the last one, then the
	/// script's frame. The frame it was taken out, its script object is made and it's raised.
	/// </summary>
	internal void Tick( int timeMs )
	{
		if ( !IsValid || !RunsScript || !IsActive )
			return;
		if ( script is null && !MakeScript() )
		{
			StopScript();
			return;
		}

		bool attack, reload;
		if ( DebugInput is { } scripted )
			(attack, reload) = scripted;
		else
			(attack, reload) = (attackDown || attackPressed, reloadPressed);
		attackPressed = reloadPressed = false;
		var input = new WeaponInput { Attack = attack, Reload = reload, WantsSwitch = switchPending, InPda = IsPda && Doom3Pda.Get( Scene ) is { } pda && pda.IsOpenFor( this ) };
		if ( switchedFrames >= 0 && ++switchedFrames <= 60 )
			return;
		switchedFrames = -1;

		if ( needsConstruct )
		{
			needsConstruct = false;
			// GetWeaponDef clears the weapon (its parms among it) before the script object is made.
			ResetViewParms();
			// It loads its GUI new too (0x100a4861), before the script object.
			ResetEntityGui();
			script.Construct( timeMs );
			script.Tick( timeMs, input with { WantsSwitch = false }, true );
			SendSpawns( timeMs );
			UpdateNozzle( timeMs );
			EndWorldSpinFrame( timeMs );
			return;
		}
		UpdateGrabber( timeMs, attack, reload );
		bool holstered = script.Tick( timeMs, input );
		SendSpawns( timeMs );
		UpdateNozzle( timeMs );
		EndWorldSpinFrame( timeMs );
		RememberBarrel();
		if ( holstered )
			CompleteSwitch( switchTarget );
	}

	bool MakeScript()
	{
		if ( Doom3ScriptSystem.Get( Scene )?.WeaponRuntimeFor( Game ) is not { } runtime || Weapon?.ScriptObject is not { } name )
			return false;
		if ( runtime.Program.FindObject( name ) is not { } type )
		{
			Log.Warning( $"Doom 3: {Definition}'s script object '{name}' isn't in the scripts" );
			return false;
		}
		script = new WeaponScript( runtime, type, this, $"{Definition}_weapon" );
		// The holder's torso runs with it, for the third-person holds.
		if ( Holds is not null )
			script.TorsoWorld = this;
		return true;
	}

	/// <summary>
	/// The inventory asks before switching away (not for forced switches). While the script runs here it's refused: the
	/// weapon is lowered first and the switch done when it's holstered. A client's weapon on the host (a proxy there) is
	/// refused too, and its owner asked to lower it, so the host's active item doesn't change mid-lower.
	/// </summary>
	protected override bool OnHolstering( BaseInventoryItem next )
	{
		if ( allowHolster )
		{
			allowHolster = false;
			return true;
		}
		if ( !IsProxy )
		{
			if ( !ticking || script is null || !script.IsLinked )
				return true;
			RequestSwitch( next );
			return false;
		}
		if ( Networking.IsHost && Holder is PlayerController && Weapon is not null )
		{
			OwnerRequestSwitch( next );
			return false;
		}
		return true;
	}

	/// <summary>
	/// Chosen again while it's active: a lowering for another weapon is called off and it's raised again. Sandbox's inventory
	/// doesn't tell the weapon when its active item is chosen again, so only tools call this (see <see cref="Doom3WeaponTrace"/>).
	/// </summary>
	internal void Reselect() => RequestSwitch( this );

	/// <summary>Lower it for another weapon (or for nothing): the game's ideal weapon changing.</summary>
	void RequestSwitch( BaseInventoryItem next )
	{
		// The soul cube can't be chosen while it's out: the game puts its ideal weapon back to the current one
		// (idPlayer::UpdateWeapon 0x10079DAD..0x10079DE6).
		if ( next is Doom3Weapon { Definition: "weapon_soulcube" } && Doom3Projectile.SoulCubeOut( Scene, Holder?.GameObject ) )
			next = this;
		if ( next == this )
		{
			// Back to this one: it's raised again if it was lowered (the script waits for WEAPON_RAISEWEAPON).
			switchPending = false;
			switchTarget = null;
			return;
		}
		switchPending = true;
		switchTarget = next;
	}

	[Rpc.Owner]
	void OwnerRequestSwitch( BaseInventoryItem next )
	{
		if ( !IsActive )
			return;
		if ( ticking && script is { IsLinked: true } )
			RequestSwitch( next );
		else
			CompleteSwitch( next );
	}

	/// <summary>
	/// Holstered: switch to the weapon asked for. The owner switches at once and the host is told to let the switch through
	/// before its own (Sandbox's inventory asks the host's copy of the weapon too).
	/// </summary>
	void CompleteSwitch( BaseInventoryItem next )
	{
		switchPending = false;
		switchTarget = null;
		switchedFrames = 0;
		var inventory = Inventory;
		if ( !inventory.IsValid() || next.IsValid() && next.Inventory != inventory )
		{
			next = null;
			if ( !inventory.IsValid() )
				return;
		}
		if ( !Networking.IsHost )
			HostCompleteSwitch( next );
		allowHolster = true;
		inventory.Switch( next, next is null );
		allowHolster = false;
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostCompleteSwitch( BaseInventoryItem next )
	{
		if ( Inventory is not { } inventory || !IsActive )
			return;
		allowHolster = true;
		inventory.Switch( next, next is null );
		allowHolster = false;
	}

	/// <summary>On the host: puts an item in a player's hands without the one in them being lowered first.</summary>
	internal static void SwitchAtOnce( BaseInventoryComponent inventory, BaseInventoryItem item )
	{
		var active = inventory.ActiveItem as Doom3Weapon;
		if ( active.IsValid() )
			active.allowHolster = true;
		inventory.Switch( item );
		if ( active.IsValid() )
			active.allowHolster = false;
	}

	/// <summary>
	/// The player's NextBestWeapon (base gamex86.dll 0x10070d40), onto the inventory: of its Doom 3 weapons, the one with the
	/// highest <c>def_weaponN</c> of the player's entityDef whose <c>weaponN_best</c> is set and that has ammo, else the
	/// fists (weapon 0); with neither, Sandbox's own best other item.
	/// </summary>
	void NextBestWeapon()
	{
		if ( Inventory is not { } inventory || Game is not { } game )
			return;
		var player = game.Decls.Entities.GetValueOrDefault( "player_doommarine" );
		Doom3Weapon best = null, fists = null;
		foreach ( var item in inventory.Items )
		{
			if ( item is not Doom3Weapon weapon || weapon.Weapon is not { Slot: >= 0 } description )
				continue;
			if ( description.Slot == 0 )
				fists ??= weapon;
			bool isBest = player is not null && game.Decls.ValueOf( player, $"weapon{description.Slot}_best" )?.Trim() is { Length: > 0 } flag && flag != "0";
			bool hasAmmo = !weapon.UsesAmmo || weapon.AmmoCount / Math.Max( description.AmmoRequired, 1 ) > 0;
			if ( game.ClipApartFromInventory && weapon.UsesAmmo )
			{
				// d3xp 0x10086993..0x10086A2D: uses carried (without the clip) plus its clip, and not an empty clip that what's
				// carried can't fill to its minclipsize (0x10085420; the double-barrel's 2).
				int clip = Math.Max( weapon.AmmoInClip, 0 );
				int uses = (weapon.AmmoCount - clip) / Math.Max( description.AmmoRequired, 1 );
				int minimum = ((IWeaponWorld)weapon).Key( "minclipsize" ) is { } text && int.TryParse( text.Trim(), out int value ) ? value : 0;
				hasAmmo = uses + clip != 0 && !(clip == 0 && minimum != 0 && uses < minimum);
			}
			if ( isBest && hasAmmo && (best is null || description.Slot > best.Weapon.Slot) )
				best = weapon;
		}
		var target = (BaseInventoryItem)best ?? fists;
		if ( target is null )
		{
			// Sandbox's choice, if it's something other than this.
			var other = inventory.GetBestItem();
			target = other == this ? null : other;
		}
		if ( target is not null )
			RequestSwitch( target );
	}

	Doom3Weapon FindCarried( string definition ) =>
		Inventory?.Items.OfType<Doom3Weapon>().FirstOrDefault( x => x.Definition?.Equals( definition, StringComparison.OrdinalIgnoreCase ) == true );

	#region IWeaponWorld

	string IWeaponWorld.Definition => Definition;

	string IWeaponWorld.Key( string key ) =>
		Game?.Decls.Entities.GetValueOrDefault( (Definition ?? "").ToLowerInvariant() ) is { } entity ? Game.Decls.ValueOf( entity, key ) : null;

	int IWeaponWorld.ClipSize => Weapon?.ClipSize ?? 0;
	int IWeaponWorld.AmmoRequired => Weapon?.AmmoRequired ?? 0;
	bool IWeaponWorld.PowerAmmo => Weapon?.PowerAmmo ?? false;
	bool IWeaponWorld.HasAmmoType => UsesAmmo && PrimaryAmmoType is not null;
	int IWeaponWorld.AmmoCount => AmmoCount;
	int IWeaponWorld.Clip => AmmoInClip;
	void IWeaponWorld.SetAmmo( int count, int clip ) => SetAmmo( count, clip );
	bool IWeaponWorld.ClipApart => Game?.ClipApartFromInventory ?? false;

	/// <summary>The owner's <c>weaponAvailable</c> (d3xp 0x1008A120): a weapon by entityDef in the same inventory.</summary>
	bool IWeaponWorld.HasWeapon( string definition ) => FindCarried( definition ) is not null;

	/// <summary>
	/// <c>launchPowerup</c> (d3xp 0x100BB870) after its ammo: the shot parms, then the host gives the holder the powerup
	/// (<see cref="Doom3Weapon.GivePowerup"/>). The game calls the muzzle flash too (0x100BB9B1) unless idWeapon +0xBB0 is set,
	/// but dhewm3 -game d3xp shows no flash when the first power is fired (tic 1980 of the artifact trace), so +0xBB0 is taken
	/// to be set for these and none is made.
	/// </summary>
	void IWeaponWorld.LaunchPowerup( string powerup, float seconds )
	{
		ShotParms();
		HostLaunchPowerup( powerup, seconds );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostLaunchPowerup( string powerup, float seconds ) => GivePowerup( powerup, seconds );

	bool IWeaponWorld.IsPowerupActive( int powerup ) => IsPowerupOn( powerup );
	WeaponAnim IWeaponWorld.FindAnim( string name ) => FindAnim( name );
	void IWeaponWorld.AnimStarted( WeaponAnim anim, int startMs, int blendMs, bool cycle ) => AnimStarted( anim, startMs, blendMs, cycle );
	void IWeaponWorld.StartSound( string shaderOrKey, int channel ) => PlaySound( SoundShader( shaderOrKey ), channel );
	void IWeaponWorld.StopSound( int channel ) => StopSound( channel );

	void IWeaponWorld.StartProjectileSound( string key, int channel )
	{
		var shader = key?.StartsWith( "snd_", StringComparison.OrdinalIgnoreCase ) == true ? Weapon?.Projectile?.Sounds.GetValueOrDefault( key ) : key;
		if ( string.IsNullOrWhiteSpace( shader ) )
			return;
		Doom3WeaponTrace.Active?.SoundStart( this, shader, channel, "projectile" );
		BroadcastSound( shader, channel );
	}

	void IWeaponWorld.LaunchProjectiles( int count, float spread, float fuseOffset, float launchPower, float damagePower ) =>
		LaunchProjectiles( count, spread, fuseOffset, launchPower, damagePower );

	bool IWeaponWorld.Melee() => Melee();
	void IWeaponWorld.SetSkin( string skin ) => SetSkin( skin );
	void IWeaponWorld.Flashlight( bool on ) => SetFlashlight( on );

	void IWeaponWorld.SetLightParm( int parm, float value )
	{
		// Parm 3 is the flashlight's brightness (weapon_flashlight's updateLightIntensity); the muzzle flash's parms aren't drawn.
		if ( parm == 3 && Weapon is { FlashIsPointLight: false } && value != flashlightIntensity )
			BroadcastFlashlight( flashlightOn, value );
	}

	/// <summary>The view model's shader parms (the BFG's charge glow, the flashlight's skin), as the game sets only the view model's.</summary>
	void IWeaponWorld.SetShaderParm( int parm, float value ) => SetViewParm( parm, value );

	void IWeaponWorld.SetJointAngles( bool worldModel, string joint, Vector3 angles )
	{
		// Turned in its own space (JOINTMOD_LOCAL): the roll (ang_z) about its forward axis, as the chaingun's barrels. The
		// model held in third person is turned by its own (the chaingun's toob by ang_y), for every machine.
		if ( worldModel )
		{
			SetWorldJointAngle( joint, angles );
			return;
		}
		if ( string.IsNullOrEmpty( joint ) || !ViewModel.IsValid() || ViewModel.GetComponent<Doom3WeaponView>() is not { } view )
			return;
		if ( angles.z != 0 || angles.x == 0 && angles.y == 0 )
			view.Spin = (joint, Vector3.Forward, angles.z);
		else if ( angles.y != 0 )
			view.Spin = (joint, Vector3.Up, angles.y);
		else
			view.Spin = (joint, Vector3.Right, angles.x);
	}

	void IWeaponWorld.FrameCommand( string command, string argument )
	{
		if ( warned.Add( $"frame command {command}" ) )
			Log.Info( $"Doom 3: {Definition}'s frame command '{command}' isn't done" );
	}

	Vector3 IWeaponWorld.Origin => Eye.Position;

	Vector3 IWeaponWorld.ViewAngles
	{
		get
		{
			var angles = Holder is PlayerController player ? player.EyeAngles : WorldRotation.Angles();
			return new Vector3( angles.pitch, angles.yaw, angles.roll );
		}
	}

	/// <summary>No invisibility powerup in Sandbox.</summary>
	bool IWeaponWorld.IsInvisible => false;

	bool IWeaponWorld.AutoReload => AutoReload;
	void IWeaponWorld.NextBestWeapon() => NextBestWeapon();

	string IWeaponWorld.IdealWeapon => switchPending ? (switchTarget as Doom3Weapon)?.Definition ?? "" : Definition;

	/// <summary>Kept only for the PDA and the soul cube, the only ones that use it (see <c>Doom3Weapon.Pda.cs</c>).</summary>
	string IWeaponWorld.PreviousWeapon => RemembersPrevious ? PdaPreviousWeapon : "";

	/// <summary>
	/// SelectWeapon( previousWeapon, false ) (0x10071120) for the soul cube: nothing with no previous weapon (a weapon number
	/// out of range), or for one no longer carried; one with no ammo only if its <c>weaponN_allowempty</c> is set
	/// (0x100712c3..0x100712fe). A previous item that isn't a Doom 3 weapon is taken out as the PDA's would be.
	/// </summary>
	void IWeaponWorld.SelectPreviousWeapon()
	{
		if ( !previousItem.IsValid() || previousItem == this || previousItem.Inventory != Inventory )
			return;
		if ( previousItem is Doom3Weapon { Weapon: { } description } weapon && weapon.UsesAmmo
			&& weapon.AmmoCount / Math.Max( description.AmmoRequired, 1 ) <= 0 && !PlayerFlag( description.Slot, "allowempty" ) )
			return;
		RequestSwitch( previousItem );
	}

	/// <summary>A <c>weaponN_*</c> flag of the player's entityDef.</summary>
	bool PlayerFlag( int slot, string flag ) =>
		slot >= 0 && Game?.Decls.Entities.GetValueOrDefault( "player_doommarine" ) is { } player
		&& Game.Decls.ValueOf( player, $"weapon{slot}_{flag}" )?.Trim() is { Length: > 0 } value && value != "0";

	/// <summary>No Doom 3 HUD in the mount: its soul cube events (<c>soulCubeNotReady</c>, <c>soulCubeReady</c>) go nowhere.</summary>
	void IWeaponWorld.HudEvent( string name ) { }

	void IWeaponWorld.SelectWeapon( string definition )
	{
		if ( IsPda )
			PdaSelectWeapon( definition );
		else if ( FindCarried( definition ) is { } weapon )
			RequestSwitch( weapon );
	}

	/// <summary>On the host it's applied in this call (an RPC to oneself runs at once); a client waits for <see cref="RadiusDamageAnswered"/>.</summary>
	bool IWeaponWorld.RadiusDamage( string damage )
	{
		HostRadiusDamage( damage );
		return !Networking.IsHost;
	}
	void IWeaponWorld.StateChanged( string state ) => Doom3WeaponTrace.Active?.WeaponState( this, state );

	void IWeaponWorld.Warn( string message )
	{
		if ( warned.Add( message ) )
			Log.Warning( $"Doom 3 weapon script: {message}" );
	}

	#endregion

	#region Traces

	void TraceSoundStart( string shader, int channel ) => Doom3WeaponTrace.Active?.SoundStart( this, shader, channel );
	void TraceSoundStop( int channel ) => Doom3WeaponTrace.Active?.SoundStop( this, channel );

	void TraceProjectiles( ProjectileDescription projectile, int count, Vector3 fromEye, Rotation aim, float launchPower )
	{
		if ( Doom3WeaponTrace.Active is not { } trace )
			return;
		for ( int i = 0; i < count; i++ )
			trace.Projectile( this, projectile.Name, fromEye, aim.Forward, projectile.Velocity.Length * launchPower );
	}

	/// <summary>What a trace records of it each game frame, in the capture's schema.</summary>
	internal WeaponTimeline.Sample Sample( int timeMs )
	{
		var s = new WeaponTimeline.Sample
		{
			Weapon = Definition,
			Slot = Weapon?.Slot ?? -1,
			State = script?.State ?? "",
			Status = WeaponTimeline.StatusName( script?.Status ?? WeaponStatus.Holstered ),
			// The flashlight's "flash" is its light (the dhewm3 traces: on from its raise).
			// A point-light weapon's flashlight is its muzzle light held on (the artifact's: dhewm3 has flash on from its raise).
			Flash = Weapon is { FlashIsPointLight: false } ? flashlightOn : timeMs < flashUntilMs || flashlightOn,
			Clip = AmmoInClip,
			ClipSize = Weapon?.ClipSize ?? 0,
			// The game's inventory count: with the clip in it for base Doom 3, apart from it for Resurrection of Evil.
			Reserve = Game?.ClipApartFromInventory == true ? AmmoCount - Math.Max( AmmoInClip, 0 ) : AmmoCount,
			AmmoType = UsesAmmo ? Weapon?.AmmoType : "",
		};
		if ( script?.Anim is { } anim )
		{
			s.Anim = anim.Name;
			s.AnimFrames = anim.Frames;
			s.AnimStart = script.AnimStart;
			s.AnimTime = timeMs - script.AnimStart;
			int length = WeaponScript.AnimLength( anim );
			int t = script.AnimCycles && length > 0 ? s.AnimTime % length : s.AnimTime;
			s.AnimFrame = anim.Rate > 0 ? Math.Clamp( (int)(t * anim.Rate / 1000) + 1, 1, Math.Max( anim.Frames, 1 ) ) : 0;
		}
		return s;
	}

	#endregion
}
