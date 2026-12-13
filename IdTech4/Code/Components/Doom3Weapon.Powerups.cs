namespace IdTech4;

/// <summary>
/// Resurrection of Evil's powerups that its artifact gives: <c>launchPowerup</c> (d3xp gamex86.dll 0x100BB870) gives the owner
/// a powerup by name for so many seconds (0x10092E80), which <c>isPowerupActive</c> (0x1007A870) asks about.
/// </summary>
/// <remarks>
/// <para>
/// The host keeps when each ends and sets which are on in every artifact weapon its holder carries (they're the only ones
/// that ask), synced from the host as a bit mask, so the owner's script, the host and late joiners read the same without
/// comparing clocks. A powerup given again while on starts its time again from now (dhewm3 -game d3xp: helltime_start again).
/// </para>
/// <para>
/// Numbers as d3xp_main.script defines them: berserk 0, invisibility 1, megahealth 2, adrenaline 3, invulnerability 4,
/// helltime 5, envirosuit 6, envirotime 7. Here: their timing and helltime's sounds (dhewm3: the player's
/// <c>snd_helltime_start</c> and <c>snd_helltime_loop</c> at the launch; <c>snd_helltime_stop</c> when it ends, from the game's
/// slow-motion state machine once helltime is off, 0x1003DF6C calling 0x10081CD0). What berserk, invulnerability and helltime do
/// is <see cref="Doom3Powers"/>; helltime's slowed world isn't done (user, 2026-12-13: no slow-mo).
/// </para>
/// </remarks>
public sealed partial class Doom3Weapon
{
	static readonly string[] PowerupNames = ["berserk", "invisibility", "megahealth", "adrenaline", "invulnerability", "helltime", "envirosuit", "envirotime"];
	const int Helltime = 5;

	static readonly Sandbox.Diagnostics.ProfileScope ScopePowerups = new( "Doom3Weapon.UpdatePowerups" );

	/// <summary>Which powerups its holder has on, bit by number, as the host last set it.</summary>
	[Sync( SyncFlags.FromHost )] public int PowerupsOn { get; set; }

	/// <summary>On the host: when each powerup ends (scene time), for the weapon the host gave it through.</summary>
	readonly float[] powerupEnds = new float[8];

	SoundHandle helltimeLoop;

	bool IsPowerupOn( int powerup ) => powerup is >= 0 and < 8 && (PowerupsOn & (1 << powerup)) != 0;

	/// <summary>On the host: a powerup on for so many seconds, told to every artifact its holder carries.</summary>
	void GivePowerup( string name, float seconds )
	{
		int number = Array.FindIndex( PowerupNames, x => x.Equals( name?.Trim(), StringComparison.OrdinalIgnoreCase ) );
		if ( number < 0 )
		{
			Log.Warning( $"Doom 3: unknown powerup '{name}'" );
			return;
		}
		powerupEnds[number] = Time.Now + seconds;
		SetPowerups( PowerupsOn | (1 << number) );
		Doom3ScriptSystem.Get( Scene )?.PowerupGivers.Add( this );
		if ( number == Helltime )
			BroadcastHelltime( true );
	}

	/// <summary>On the host: which are on, and when they end, the same in every artifact its holder carries.</summary>
	void SetPowerups( int mask )
	{
		PowerupsOn = mask;
		foreach ( var other in Inventory?.Items.OfType<Doom3Weapon>() ?? [] )
			if ( other != this && other.IsArtifact )
			{
				other.PowerupsOn = mask;
				Array.Copy( powerupEnds, other.powerupEnds, powerupEnds.Length );
			}
	}

	/// <summary>
	/// On the host, each frame (from <see cref="Doom3ScriptSystem"/>, as the weapon's own update stops while it's put away):
	/// those whose time is up go off. False when none it gave are left.
	/// </summary>
	internal bool UpdatePowerups()
	{
		if ( PowerupsOn == 0 || !Networking.IsHost )
			return false;
		using var _ = ScopePowerups.Start();
		int mask = PowerupsOn;
		for ( int i = 0; i < powerupEnds.Length; i++ )
			if ( (mask & (1 << i)) != 0 && powerupEnds[i] > 0 && powerupEnds[i] <= Time.Now )
			{
				mask &= ~(1 << i);
				powerupEnds[i] = 0;
				if ( i == Helltime )
					BroadcastHelltime( false );
			}
		if ( mask != PowerupsOn )
			SetPowerups( mask );
		return powerupEnds.Any( x => x > 0 );
	}

	/// <summary>The player's helltime sounds, for everyone: start and loop when it's given, stop when it ends.</summary>
	[Rpc.Broadcast]
	void BroadcastHelltime( bool on )
	{
		if ( Application.IsDedicatedServer || Game is not { } game )
			return;
		var player = game.Decls.Entities.GetValueOrDefault( "player_doommarine" );
		string Key( string key ) => player is null ? null : game.Decls.ValueOf( player, key );
		if ( helltimeLoop.IsValid() )
			helltimeLoop.Stop();
		helltimeLoop = default;
		// On the player's channels as dhewm3 has them: start on any (0), the loop on demonic (10).
		if ( on )
		{
			PlayPowerupSound( Key( "snd_helltime_start" ), 0 );
			helltimeLoop = PlayPowerupSound( Key( "snd_helltime_loop" ), 10 );
		}
		else
			PlayPowerupSound( Key( "snd_helltime_stop" ), 0 );
	}

	SoundHandle PlayPowerupSound( string shader, int channel )
	{
		if ( string.IsNullOrWhiteSpace( shader ) || FindSound( shader ) is not { } sound )
			return default;
		if ( !IsProxy )
			Doom3WeaponTrace.Active?.SoundStart( this, shader, channel, "player1" );
		var on = Holder?.GameObject ?? GameObject;
		var handle = on.PlaySound( sound );
		if ( handle.IsValid() && !IsProxy )
			handle.SpacialBlend = 0;
		return handle;
	}

	void StopPowerupSounds()
	{
		if ( helltimeLoop.IsValid() )
			helltimeLoop.Stop();
		helltimeLoop = default;
	}
}
