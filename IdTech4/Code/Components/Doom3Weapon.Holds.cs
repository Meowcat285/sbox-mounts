using IdTech4.Weapons;

namespace IdTech4;

/// <summary>
/// Third-person holds: the holder's body plays the marine's own torso animations for the weapon (see
/// <see cref="Doom3Holds"/>), chosen by the player's torso script (<see cref="TorsoScript"/>), which the weapon's owner runs
/// with the weapon's script. Every other machine is told which animation started through <see cref="HoldAnim"/>, so a
/// player who joins later sees the one playing.
/// </summary>
public sealed partial class Doom3Weapon : ITorsoWorld
{
	/// <summary>
	/// The torso animation the owner's torso script last started: a count (so the same one started again is seen), its
	/// full name, its blend-in in milliseconds and whether it cycles, as <c>count|name|blend|cycle</c>.
	/// </summary>
	[Sync] public string HoldAnim { get; set; }

	int holdSerial;

	/// <summary>The synced animation this machine last started.</summary>
	string holdApplied;

	/// <summary>What's playing on this machine: the animation and the one it blends in over.</summary>
	(int Index, double Start, bool Cycle) holdCurrent = (-1, 0, true), holdPrevious = (-1, 0, true);
	double blendStart, blendSeconds;

	Doom3Holds.HoldSet holdSet;
	bool holdSetLooked;

	/// <summary>
	/// The holder whose own first person shadow this weapon turned off, with what it was before, while the marine's holds
	/// pose the body. A player's later weapon takes the claim over, so the one put away after it doesn't give it back early.
	/// </summary>
	static readonly Dictionary<PlayerController, (bool Was, Doom3Weapon By)> ownShadows = [];

	PlayerController shadowHolder;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeHold = new( "Doom3Weapon.Hold" );

	/// <summary>This weapon's holds, made the first time they're needed (null without them).</summary>
	Doom3Holds.HoldSet Holds
	{
		get
		{
			if ( !holdSetLooked && Game is { } game && Definition is { } definition )
			{
				holdSetLooked = true;
				holdSet = Doom3Holds.For( game, definition );
			}
			return holdSet;
		}
	}

	(string Name, int Frames, float Rate)? ITorsoWorld.FindTorsoAnim( string name )
	{
		if ( Game is not { } game || Doom3Holds.FindMarineAnim( game, Definition, name ) is not { } anim )
			return null;
		// The animation's length is its first clip's (the down one of a pitch triplet; all three are as long in the game's files).
		var (frames, rate) = game.AnimationLength( anim.Paths[0] );
		return (anim.Name, frames, rate);
	}

	void ITorsoWorld.TorsoAnimStarted( string name, int startMs, int blendMs, bool cycle )
	{
		HoldAnim = $"{++holdSerial}|{name}|{blendMs}|{(cycle ? 1 : 0)}";
		StartHold( HoldAnim );
	}

	void ITorsoWorld.Warn( string message )
	{
		if ( warned.Add( message ) )
			Log.Warning( $"Doom 3 player script: {message}" );
	}

	/// <summary>Start a torso animation on this machine, as <see cref="HoldAnim"/> gives it.</summary>
	void StartHold( string synced )
	{
		holdApplied = synced;
		if ( Holds is not { } set || synced?.Split( '|' ) is not { Length: 4 } parts )
			return;
		var name = parts[1];
		string prefix = Doom3Holds.Prefix( Definition ) + "_";
		int index = set.IndexOf( name.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ? name[prefix.Length..] : name );
		if ( index < 0 )
			return;
		double now = Time.NowDouble;
		// What was playing keeps going while the new one blends in over it.
		holdPrevious = holdCurrent.Index >= 0 ? holdCurrent : (index, now, parts[3] == "1");
		holdCurrent = (index, now, parts[3] == "1");
		blendStart = now;
		blendSeconds = int.TryParse( parts[2], out int ms ) ? ms / 1000.0 : 0;
	}

	/// <summary>
	/// The body plays the hold on every machine, every frame the weapon's out. Without holds (a mount without the marine's
	/// model, or a body whose graph has no <c>hold_pose</c> slot) it's held as one of the engine's stances.
	/// </summary>
	protected override void UpdateBodyAnimations( SkinnedModelRenderer body )
	{
		using var _ = ScopeHold.Start();
		if ( Holds is not { } set || !Doom3Holds.Connect( body, set ) )
		{
			base.UpdateBodyAnimations( body );
			return;
		}
		if ( HoldAnim != holdApplied )
			StartHold( HoldAnim );
		if ( holdCurrent.Index < 0 )
			holdCurrent = holdPrevious = (Math.Max( set.IndexOf( "idle" ), 0 ), Time.NowDouble, true);

		double now = Time.NowDouble;
		float previousWeight = blendSeconds > 0 ? (float)Math.Clamp( 1 - (now - blendStart) / blendSeconds, 0, 1 ) : 0;
		Doom3Holds.Pose( body,
			set.Pack( holdCurrent.Index, (float)(now - holdCurrent.Start), holdCurrent.Cycle ),
			set.Pack( holdPrevious.Index, (float)(now - holdPrevious.Start), holdPrevious.Cycle ),
			previousWeight );
		ClaimOwnShadow();
	}

	/// <summary>
	/// The holder's body casts no shadow in its own first person view while the weapon's held with the marine's holds. As the
	/// game does in single player (gamex86 0x10083E07 for the player's body and head, 0x100A6518 in PresentWeapon for the
	/// world weapon): unless <c>g_showPlayerShadow</c> (default 0) or <c>pm_thirdPerson</c> is set, they suppress their
	/// shadow in the owner's view. The holds raise the body's arms to the marine's aim, in front of the eye, and the engine's
	/// first person shadow copies of them (PlayerController.CastShadowsInFirstPerson) put the view model in their shadow:
	/// lit only by the ambient, it was much darker than before the holds (222cd94a, the user's 2026-12-13 report). The engine
	/// setting does only the viewer's own view; other players' bodies keep their shadows, as in the game.
	/// </summary>
	void ClaimOwnShadow()
	{
		if ( Holder is not PlayerController player || player.IsProxy )
			return;
		if ( ownShadows.TryGetValue( player, out var claim ) )
		{
			if ( claim.By != this )
				ownShadows[player] = (claim.Was, this);
		}
		else
		{
			// Players gone without their weapon giving the claim back (a scene change)
			foreach ( var gone in ownShadows.Keys.Where( x => !x.IsValid() ).ToList() )
				ownShadows.Remove( gone );
			ownShadows[player] = (player.CastShadowsInFirstPerson, this);
		}
		shadowHolder = player;
		if ( player.CastShadowsInFirstPerson )
			player.CastShadowsInFirstPerson = false;
	}

	/// <summary>Gives the holder's own shadow back as it was, if this weapon still holds the claim.</summary>
	void ReleaseOwnShadow()
	{
		var player = shadowHolder;
		shadowHolder = null;
		if ( player is null || !ownShadows.TryGetValue( player, out var claim ) || claim.By != this )
			return;
		ownShadows.Remove( player );
		if ( player.IsValid() )
			player.CastShadowsInFirstPerson = claim.Was;
	}

	/// <summary>
	/// Whether a body holds it with the marine's holds: a player's body whose graph has the slot (assumed until its graph
	/// runs), and the weapon has holds.
	/// </summary>
	bool UsesHolds( SkinnedModelRenderer body ) =>
		Holder is PlayerController && Holds is not null && body.IsValid()
		&& (!body.Animation.IsValid || body.Animation.ExternalGraphs.Contains( Doom3Holds.Slot ));

	/// <summary>The body lets go of the hold when the weapon's put away.</summary>
	void ReleaseHold()
	{
		holdCurrent = holdPrevious = (-1, 0, true);
		ReleaseOwnShadow();
		// What's synced now is the last one of this time out (its lower): taken out again, it waits for its raise.
		holdApplied = HoldAnim;
		if ( holdSet is not null && HolderRenderer is { } body && body.IsValid() )
			Doom3Holds.Disconnect( body, holdSet );
	}
}
