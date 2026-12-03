using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// The states of each weapon's script (<c>script/weapon_*.script</c>), written out as they are there. A state is an
/// iterator: it yields null to wait for the next frame (<c>waitFrame</c>), and a <see cref="StateChange"/> to go to
/// another state (<c>weaponState</c>).
/// </summary>
/// <remarks>
/// <para>Left out: lowering (weapons are put away at once), cinematics, invisibility skins, the BFG's GUI and glow, the
/// flashlight's dimming, and what the scripts do only for clients in multiplayer (<c>WEAPON_NETFIRING</c> and the
/// others), since here the owner runs the script and the host is told what it does.</para>
/// <para>The chaingun counts game frames, of which the game has 60 a second (<c>GAME_FPS</c>), so they're counted in
/// time here. Some scripts compare times oddly, such as the BFG's that compares the time since the game started with
/// how long the trigger has to be held: those are kept as they are.</para>
/// </remarks>
public sealed partial class Doom3Weapon
{
	float nextAttack;

	/// <summary>The weapon's script object, or "" if it isn't known.</summary>
	string Script => Weapon?.ScriptObject ?? "";

	/// <summary>A number that the scripts all share, such as <c>GAME_FPS</c>.</summary>
	float Global( string name, float fallback ) => Weapon?.Defines?.Get( name, fallback ) ?? fallback;

	static IEnumerable<object> WaitUntil( Func<bool> condition )
	{
		while ( !condition() )
			yield return null;
	}

	/// <summary><c>autoReload</c>: whether an empty weapon reloads itself when fired.</summary>
	bool AutoReloads => AutoReload;

	/// <summary><c>init</c>: what's set up before the first state.</summary>
	IEnumerable<object> Init()
	{
		nextAttack = 0;
		switch ( Script )
		{
			case "weapon_handgrenade":
				GrenadeNade();
				break;
			case "weapon_flashlight":
				flashlightIsOn = true;
				UpdateFlashlightSkin();
				SetFlashlight( true );
				break;
			case "weapon_chaingun":
				barrelAngle = currentRate = startRate = endRate = spinStart = spinEnd = 0;
				break;
		}
		yield return Goto( RaiseState );
	}

	/// <summary>What each script does when it's put away (<c>destroy</c>), and what's left over of its states.</summary>
	void OnScriptDestroyed()
	{
		switch ( Script )
		{
			case "weapon_chainsaw":
				StopSound( "weapon" );
				PlaySound( "snd_putaway", "item" );
				break;
			case "weapon_chaingun":
				StopSound( "body3" );
				barrelAngle = currentRate = startRate = endRate = 0;
				UpdateSpin();
				break;
			case "weapon_flashlight":
				SetFlashlight( false );
				break;
		}
	}

	#region Shared states

	IEnumerable<object> RaiseState()
	{
		switch ( Script )
		{
			case "weapon_rocketlauncher":
				UpdateRocketSkin();
				break;
			case "weapon_handgrenade":
				// The game puts it away and picks another weapon. Here it waits for grenades.
				foreach ( var x in WaitUntil( () => AmmoAvailable() > 0 ) ) yield return x;
				break;
		}

		PlayAnim( "raise" );
		float blend = Define( "RAISE_TO_IDLE", 0 );
		foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		if ( Script == "weapon_chaingun" )
			PlayCycle( "idle" );
		yield return Goto( IdleState, "RAISE_TO_IDLE" );
	}

	IEnumerable<object> IdleState() => Script switch
	{
		"weapon_fists" or "weapon_flashlight" or "weapon_handgrenade" => MeleeIdle(),
		"weapon_chainsaw" => ChainsawIdle(),
		"weapon_chaingun" => ChaingunIdle(),
		_ => GunIdle(),
	};

	IEnumerable<object> FireState() => Script switch
	{
		"weapon_fists" => FistsFire(),
		"weapon_flashlight" => FlashlightFire(),
		"weapon_chainsaw" => ChainsawFire(),
		"weapon_machinegun" or "weapon_plasmagun" => RepeatingFire(),
		"weapon_chaingun" => ChaingunFire(),
		"weapon_handgrenade" => GrenadeFire(),
		"weapon_bfg" => BfgFire(),
		_ => GunFire(),
	};

	IEnumerable<object> ReloadState() => Script switch
	{
		"weapon_shotgun" => ShotgunReload(),
		"weapon_chaingun" => ChaingunReload(),
		"weapon_rocketlauncher" => RocketReload(),
		_ => GunReload(),
	};

	/// <summary>Whether to reload by hand: reload was pressed and there's more to load (<c>WEAPON_RELOAD</c>).</summary>
	bool WantsToReload( int ammoClip ) => reloadPressed && AmmoAvailable() > ammoClip && ammoClip < ClipSize();

	/// <summary>Play the low ammo sound, if the clip is down to the script's <c>LOWAMMO</c>.</summary>
	void LowAmmo()
	{
		if ( Define( "LOWAMMO", -1 ) is var low && low >= 0 && AmmoInClip() == (int)low )
			PlaySound( "snd_lowammo", "item" );
	}

	#endregion

	#region Guns: pistol, shotgun, machine gun, plasma gun, rocket launcher, BFG

	IEnumerable<object> GunIdle()
	{
		// The pistol and the BFG have their own idles for when they're empty.
		if ( AmmoInClip() == 0 && Script is "weapon_pistol" or "weapon_bfg" )
			PlayCycle( "idle_empty" );
		else
			PlayCycle( "idle" );

		while ( true )
		{
			int ammoClip = AmmoInClip();
			if ( Time.Now >= nextAttack && attackHeld )
			{
				if ( ammoClip > 0 )
					yield return Goto( FireState, "IDLE_TO_FIRE" );
				else if ( AmmoAvailable() > 0 && AutoReloads )
					yield return Goto( ReloadState, "IDLE_TO_RELOAD" );
				else if ( Script == "weapon_shotgun" )
					yield return Goto( ShotgunNoAmmo, "IDLE_TO_NOAMMO" );
			}
			if ( WantsToReload( ammoClip ) )
				yield return Goto( ReloadState, "IDLE_TO_RELOAD" );
			yield return null;
		}
	}

	/// <summary>The pistol's, shotgun's and rocket launcher's: one shot, then the rest of its animation.</summary>
	IEnumerable<object> GunFire()
	{
		nextAttack = Time.Now + Define( "FIRERATE", Define( "FIREDELAY", 0.5f ) );
		LowAmmo();
		LaunchProjectiles( (int)Define( "NUMPROJECTILES", 1 ), Weapon.Spread, 0, 1, 1 );
		PlayAnim( "fire" );
		float blend = Define( "FIRE_TO_IDLE", 0 );
		foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		if ( Script == "weapon_rocketlauncher" )
			UpdateRocketSkin();
		yield return Goto( IdleState, "FIRE_TO_IDLE" );
	}

	/// <summary>The machine gun's and plasma gun's: they fire again while the animation plays, if the trigger's held.</summary>
	IEnumerable<object> RepeatingFire()
	{
		nextAttack = Time.Now + Define( "FIRERATE", 0.1f );
		LowAmmo();
		LaunchProjectiles( (int)Define( "NUMPROJECTILES", 1 ), Weapon.Spread, 0, 1, 1 );
		PlayAnim( "fire" );
		float blend = Define( "FIRE_TO_IDLE", 0 );
		while ( !AnimDone( blend ) )
		{
			if ( Time.Now >= nextAttack && attackHeld && AmmoInClip() > 0 )
				yield return Goto( FireState );
			yield return null;
		}
		yield return Goto( IdleState, "FIRE_TO_IDLE" );
	}

	IEnumerable<object> GunReload()
	{
		PlayAnim( "reload" );
		float blend = Define( "RELOAD_TO_IDLE", 0 );
		foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		AddToClip( ClipSize() );
		yield return Goto( IdleState, "RELOAD_TO_IDLE" );
	}

	IEnumerable<object> ShotgunNoAmmo()
	{
		PlayAnim( "noammo" );
		float blend = Define( "NOAMMO_TO_IDLE", 0 );
		foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		yield return Goto( IdleState, "NOAMMO_TO_IDLE" );
	}

	/// <summary>A shell or two at a time, until it's full or the trigger's pulled.</summary>
	IEnumerable<object> ShotgunReload()
	{
		int clipSize = ClipSize();
		PlayAnim( "reload_start" );
		foreach ( var x in WaitUntil( () => AnimDone( 0 ) ) ) yield return x;
		int ammoAvail = AmmoAvailable();
		int ammoClip = AmmoInClip();
		while ( ammoClip < clipSize && ammoClip < ammoAvail )
		{
			PlayAnim( "reload_loop" );
			while ( !AnimDone( 0 ) )
			{
				if ( attackHeld && ammoClip > 0 )
					break;
				yield return null;
			}
			if ( !AnimDone( 0 ) )
				break;
			AddToClip( (int)Define( "RELOADRATE", 2 ) );
			yield return null;
			if ( attackHeld )
				break;
			ammoAvail = AmmoAvailable();
			ammoClip = AmmoInClip();
		}
		PlayAnim( "reload_end" );
		yield return null;
		float blend = Define( "RELOAD_TO_IDLE", 0 );
		while ( !AnimDone( blend ) )
		{
			if ( attackHeld )
				yield return Goto( FireState, "RELOAD_TO_FIRE" );
			yield return null;
		}
		yield return Goto( IdleState, "RELOAD_TO_IDLE" );
	}

	/// <summary>The rockets are put in partway through, which is when it's seen loaded.</summary>
	IEnumerable<object> RocketReload()
	{
		PlayAnim( "reload" );
		float frame = Define( "RELOAD_FRAME", 0 );
		foreach ( var x in WaitUntil( () => AnimDone( frame ) ) ) yield return x;
		AddToClip( ClipSize() );
		UpdateRocketSkin();
		float blend = Define( "RELOAD_TO_IDLE", 0 );
		foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		yield return Goto( IdleState, "RELOAD_TO_IDLE" );
	}

	/// <summary>How many rockets are seen loaded: as many as are in it, up to 5.</summary>
	void UpdateRocketSkin() => SetSkin( $"skins/models/weapons/{Math.Clamp( AmmoInClip(), 0, 5 )}rox" );

	/// <summary>
	/// Charged while the trigger's held, up to its fuse. Held a little longer than that, it blows up in the hands
	/// (<c>OverCharge</c>).
	/// </summary>
	IEnumerable<object> BfgFire()
	{
		float fuse = Define( "FUSE", 2 );
		PlayAnim( "fire_begin" );
		float currentTime = Time.Now;
		float fuseStart = currentTime;
		float fuseEnd = currentTime + fuse;
		while ( currentTime < fuseEnd )
		{
			// As the script has it: the time since the game started, not since the trigger was pulled.
			if ( currentTime > Define( "MINRELEASETIME", 0.05f ) && !attackHeld )
				break;
			yield return null;
			currentTime = Time.Now;
		}
		if ( attackHeld )
		{
			currentTime = Time.Now;
			fuseEnd = currentTime + Define( "SHORTFUSE", 0.5f );
			while ( attackHeld && currentTime < fuseEnd )
			{
				yield return null;
				currentTime = Time.Now;
			}
		}

		if ( currentTime >= fuseEnd )
		{
			OverCharge();
		}
		else
		{
			float timeHeld = currentTime - fuseStart;
			float maxPower = Define( "MAXPOWER", 4 );
			float power = MathF.Min( maxPower * (timeHeld / fuse), maxPower );
			PlayAnim( "fire" );
			LaunchProjectiles( (int)Define( "NUMPROJECTILES", 1 ), Weapon.Spread, timeHeld, 1, power );
			float blend = Define( "FIRE_TO_IDLE", 0 );
			foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		}
		yield return Goto( IdleState, "FIRE_TO_IDLE" );
	}

	void OverCharge()
	{
		TakePrimaryAmmo( Math.Clamp( AmmoInClip(), 0, ClipSize() ) );
		PlaySound( "snd_explode", null );
		HostRadiusDamage( "damage_bfg_overcharge" );
	}

	/// <summary><c>radiusDamage</c> from where the weapon is, with damage that it names (or by its own key).</summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void HostRadiusDamage( string damage )
	{
		if ( Game is not { } game )
			return;
		var description = WeaponDecls.ReadDamage( game.Decls, damage );
		if ( description is null )
			return;
		var origin = Holder is PlayerController player ? player.EyeTransform.Position : WorldPosition;
		Doom3Projectile.RadiusDamage( Scene, origin, description, 1, Holder?.GameObject ?? GameObject, GameObject );
	}

	/// <summary>The name of the damage that the weapon's entityDef gives for a key, such as <c>def_damage_inhand</c>.</summary>
	string DamageKey( string key ) =>
		Game?.Decls.Entities.GetValueOrDefault( (Definition ?? "").ToLowerInvariant() ) is { } entity ? Game.Decls.ValueOf( entity, key ) : null;

	#endregion

	#region Chaingun

	float barrelAngle, currentRate, startRate, endRate, spinStart, spinEnd;

	/// <summary>How fast the barrels turn when they're up to speed, in degrees a second.</summary>
	float BarrelSpeed => Define( "BARREL_SPEED", 60 * (Global( "GAME_FPS", 60 ) / Define( "FIRE_SKIPFRAMES", 7 )) );

	void UpdateBarrel()
	{
		float now = Time.Now;
		if ( now < spinEnd )
		{
			float t = (now - spinStart) / (spinEnd - spinStart);
			currentRate = startRate + t * (endRate - startRate);
		}
		else
		{
			currentRate = endRate;
		}
		if ( currentRate != 0 )
		{
			barrelAngle = (barrelAngle + currentRate * Time.Delta) % 360;
			UpdateSpin();
		}
	}

	/// <summary>
	/// The view model's barrels turn about the local X of its joint <c>spinner</c>: the script sets the joint's roll
	/// (<c>ang_z</c>, with <c>JOINTMOD_LOCAL</c>), which in the game's angles is a turn about its forward axis.
	/// </summary>
	void UpdateSpin()
	{
		if ( ViewModel.IsValid() && ViewModel.GetComponent<Doom3WeaponView>() is { } view )
			view.Spin = ("spinner", Vector3.Forward, barrelAngle);
	}

	void SpinUp()
	{
		startRate = currentRate;
		endRate = BarrelSpeed;
		spinStart = Time.Now;
		spinEnd = spinStart + (endRate - currentRate) / (BarrelSpeed / Define( "BARREL_ACCEL_TIME", 0.4f ));
		PlaySound( "snd_windup", "body3" );
	}

	void SpinDown()
	{
		startRate = currentRate;
		endRate = 0;
		spinStart = Time.Now;
		spinEnd = spinStart + (currentRate - endRate) / (BarrelSpeed / Define( "BARREL_DECCEL_TIME", 1 ));
		PlaySound( "snd_winddown", "body3" );
	}

	IEnumerable<object> ChaingunIdle()
	{
		while ( true )
		{
			int ammoClip = AmmoInClip();
			if ( attackHeld )
			{
				if ( ammoClip > 0 )
					yield return Goto( FireState, "IDLE_TO_FIRE" );
				else if ( AmmoAvailable() > 0 && AutoReloads )
					yield return Goto( ReloadState, "IDLE_TO_RELOAD" );
			}
			if ( WantsToReload( ammoClip ) )
				yield return Goto( ReloadState, "IDLE_TO_RELOAD" );
			UpdateBarrel();
			yield return null;
		}
	}

	IEnumerable<object> ChaingunFire()
	{
		SpinUp();
		while ( currentRate < endRate && !reloadPressed && attackHeld && AmmoInClip() > 0 )
		{
			UpdateBarrel();
			yield return null;
		}
		PlaySound( "snd_spin", "body3" );
		// It fires every so many game frames.
		float interval = Define( "FIRE_SKIPFRAMES", 7 ) / Global( "GAME_FPS", 60 );
		while ( !reloadPressed && attackHeld && AmmoInClip() > 0 )
		{
			LaunchProjectiles( (int)Define( "NUMPROJECTILES", 1 ), Weapon.Spread, 0, 1, 1 );
			PlaySound( "snd_fire", "weapon" );
			LowAmmo();
			float until = Time.Now + interval;
			while ( Time.Now < until )
			{
				UpdateBarrel();
				yield return null;
			}
		}
		SpinDown();
		yield return Goto( IdleState, "WINDDOWN_TO_IDLE" );
	}

	IEnumerable<object> ChaingunReload()
	{
		PlayAnim( "reload" );
		float blend = Define( "RELOAD_TO_IDLE", 0 );
		while ( !AnimDone( blend ) )
		{
			UpdateBarrel();
			yield return null;
		}
		AddToClip( ClipSize() );
		PlayCycle( "idle" );
		yield return Goto( IdleState, "RELOAD_TO_IDLE" );
	}

	#endregion

	#region Fists, flashlight, chainsaw and grenades

	/// <summary>The fists', flashlight's and grenades' idle: anything held on the trigger is an attack.</summary>
	IEnumerable<object> MeleeIdle()
	{
		PlayCycle( "idle" );
		while ( true )
		{
			if ( attackHeld )
				yield return Goto( FireState, Script == "weapon_fists" ? "IDLE_TO_PUNCH" : "IDLE_TO_FIRE" );
			// The flashlight is turned off and on with reload, but only in multiplayer.
			if ( Script == "weapon_flashlight" && reloadPressed && Networking.IsActive )
				yield return Goto( ToggleFlashlight, "IDLE_TO_RELOAD" );
			yield return null;
		}
	}

	bool side;

	IEnumerable<object> FistsFire()
	{
		do
		{
			PlayAnim( side ? "punch_left" : "punch_right" );
			foreach ( var x in Wait( 0.1f ) ) yield return x;
			Melee();
			float blend = Define( "PUNCH_TO_IDLE", 0 );
			foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
			side = !side;
		}
		while ( attackHeld );
		yield return Goto( IdleState, "PUNCH_TO_IDLE" );
	}

	bool flashlightIsOn;

	IEnumerable<object> FlashlightFire()
	{
		do
		{
			PlayAnim( "fire" );
			foreach ( var x in Wait( 0.1f ) ) yield return x;
			Melee();
			float blend = Define( "FIRE_TO_IDLE", 0 );
			foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
			yield return null;
		}
		while ( attackHeld );
		yield return Goto( IdleState, "FIRE_TO_IDLE" );
	}

	IEnumerable<object> ToggleFlashlight()
	{
		PlayAnim( "reload" );
		foreach ( var x in Wait( 0.2f ) ) yield return x;
		flashlightIsOn = !flashlightIsOn;
		UpdateFlashlightSkin();
		SetFlashlight( flashlightIsOn );
		float blend = Define( "RELOAD_TO_IDLE", 0 );
		foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		yield return Goto( IdleState, "RELOAD_TO_IDLE" );
	}

	void UpdateFlashlightSkin() => SetSkin( Weapon?.Skins.GetValueOrDefault( flashlightIsOn ? "skin_on" : "skin_off" ) );

	IEnumerable<object> ChainsawIdle()
	{
		PlayCycle( "idle" );
		while ( true )
		{
			if ( Time.Now >= nextAttack && attackHeld )
				yield return Goto( FireState, "IDLE_TO_FIRE" );
			yield return null;
		}
	}

	IEnumerable<object> ChainsawFire()
	{
		PlayAnim( "melee_start" );
		Melee();
		PlaySound( "snd_startattack", "weapon" );
		foreach ( var x in WaitUntil( () => AnimDone( 3 ) ) ) yield return x;
		PlaySound( "snd_attack", "weapon" );
		foreach ( var x in WaitUntil( () => AnimDone( 0 ) ) ) yield return x;
		PlayCycle( "melee_loop" );
		nextAttack = Time.Now;
		while ( attackHeld )
		{
			if ( Time.Now >= nextAttack )
			{
				Melee();
				nextAttack = Time.Now + Define( "FIRERATE", 0.1f );
			}
			yield return null;
		}
		PlaySound( "snd_stopattack", "weapon" );
		PlayAnim( "melee_end" );
		foreach ( var x in WaitUntil( () => AnimDone( 0 ) ) ) yield return x;
		yield return Goto( IdleState, "FIRE_TO_IDLE" );
	}

	bool showGrenade = true;

	void GrenadeNade()
	{
		showGrenade = true;
		UpdateGrenadeSkin();
	}

	void GrenadeNoNade()
	{
		showGrenade = false;
		UpdateGrenadeSkin();
	}

	void UpdateGrenadeSkin()
	{
		if ( Script == "weapon_handgrenade" )
			SetSkin( Weapon?.Skins.GetValueOrDefault( showGrenade ? "skin_nade" : "skin_nonade" ) );
	}

	/// <summary>
	/// Its fuse is lit when the trigger's pulled. It's thrown harder the longer it's held, and blows up in the hand if
	/// it's held as long as its fuse.
	/// </summary>
	IEnumerable<object> GrenadeFire()
	{
		PlaySound( Weapon.Projectile?.Sounds.GetValueOrDefault( "snd_throw" ), "body" );
		PlayAnim( "throw_start" );
		float fuse = Define( "FUSE", 3 );
		float currentTime = Time.Now;
		float fuseStart = currentTime;
		float fuseEnd = currentTime + fuse;
		while ( currentTime < fuseEnd )
		{
			if ( currentTime > fuseStart + Define( "MINRELEASETIME", 0.05f ) && !attackHeld )
				break;
			yield return null;
			currentTime = Time.Now;
		}

		float timeHeld = currentTime - fuseStart;
		float power = MathF.Min( timeHeld + Define( "MINPOWER", 1.5f ), Define( "MAXPOWER", 6 ) );
		bool exploded = false;
		if ( timeHeld < Define( "QUICKTHROWTIME", 0.2f ) )
		{
			PlayAnim( "throw_quick" );
			foreach ( var x in Wait( Define( "QUICKTHROWLAUNCH", 0.55f ) ) ) yield return x;
		}
		else if ( timeHeld < fuse )
		{
			PlayAnim( "throw" );
			foreach ( var x in Wait( Define( "NORMALTHROWLAUNCH", 0.3f ) ) ) yield return x;
		}
		else
		{
			ExplodeInHand();
			exploded = true;
		}

		if ( !exploded )
		{
			GrenadeNoNade();
			LaunchProjectiles( (int)Define( "NUMPROJECTILES", 1 ), Weapon.Spread, Time.Now - fuseStart, power, 1 );
			float blend = Define( "FIRE_TO_IDLE", 0 );
			foreach ( var x in WaitUntil( () => AnimDone( blend ) ) ) yield return x;
		}

		// The game puts it away when they've run out. Here it waits for more, empty-handed.
		foreach ( var x in WaitUntil( () => AmmoAvailable() > 0 ) ) yield return x;
		GrenadeNade();
		yield return Goto( IdleState, "FIRE_TO_IDLE" );
	}

	void ExplodeInHand()
	{
		GrenadeNoNade();
		PlaySound( "snd_explode", null );
		TakePrimaryAmmo( (int)Define( "NUMPROJECTILES", 1 ) );
		if ( DamageKey( "def_damage_inhand" ) is { } damage )
			HostRadiusDamage( damage );
	}

	#endregion
}
