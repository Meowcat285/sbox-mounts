namespace IdTech4;

/// <summary>
/// Whom of a map's characters the local player looks at: their name is on the HUD, and Sandbox's use key talks to them, as
/// it presses Doom 3's GUIs (<see cref="Doom3GuiFocus"/>). Does nothing where there's nobody with a name.
/// </summary>
/// <remarks>
/// From base gamex86.dll:
/// <list type="bullet">
/// <item>UpdateFocus (0x100715a0) looks 80 units ahead (0x101b0a98) for an actor that can be talked to or is busy, by its
/// model or its head's; one that's found stays for 300 ms after the last look that met them, and with attack held nobody
/// new is.</item>
/// <item>Weapon_NPC (0x1007a250): while somebody living is, attack talks to them, and the weapon is lowered. Here attack
/// stays the weapon's, as it does before a GUI, so the weapon stays up too.</item>
/// <item>The game has all this in single player only. Here every player has it, and whoever asks is who's talked to.</item>
/// </list>
/// </remarks>
public sealed class Doom3Talk : GameObjectSystem<Doom3Talk>
{
	/// <summary>How far the view reaches characters, in units, and how long one stays after it leaves them, in seconds.</summary>
	internal const float Range = 80;
	const float Linger = 0.3f;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeUpdate = new( "Doom3Talk.Update" );

	Doom3Actor focused;
	RealTimeSince sinceHit;

	public Doom3Talk( Scene scene ) : base( scene )
	{
		// After the GUIs (5), which take the key first.
		Listen( Stage.StartUpdate, 6, Update, "Doom3Talk" );
	}

	/// <summary>Whom the local player looks at, if anyone.</summary>
	internal Doom3Actor Focused => focused;

	void Update()
	{
		if ( Scene.IsEditor || focused is null && Doom3Actors.Get( Scene ) is not { Count: > 0 } )
			return;
		using var _ = ScopeUpdate.Start();
		var guis = Doom3GuiFocus.Get( Scene );
		var player = guis?.LocalPlayer();
		bool isFree = player.IsValid() && guis.Focused is null && Doom3Pda.Get( Scene ) is not { IsOpen: true };
		if ( isFree && Find( player ) is { } found && (focused is not null || !Input.Down( "attack1", false )) )
		{
			sinceHit = 0;
			Focus( found );
		}
		else if ( focused is not null && (!isFree || sinceHit > Linger || !focused.IsValid() || !focused.HasName) )
			Focus( null );

		if ( focused is not { TakesTalk: true } )
			return;
		if ( Input.Pressed( "use" ) )
			focused.AskToTalk();
		// So it doesn't also reach Sandbox's own use.
		Input.Clear( "use" );
	}

	Doom3Actor Find( PlayerController player )
	{
		var eye = player.EyePosition;
		bool isNear = false;
		foreach ( var actor in Doom3Actors.Get( Scene ).All )
			if ( actor.IsValid() && actor.HasName && actor.Bounds.ClosestPoint( eye ).Distance( eye ) < Range )
			{
				isNear = true;
				break;
			}
		if ( !isNear )
			return null;
		var look = Scene.Trace.Ray( eye, eye + player.EyeAngles.Forward * Range ).IgnoreGameObjectHierarchy( player.GameObject );
		return Doom3Projectile.Hit( Scene, look ).GameObject?.Components.GetInAncestorsOrSelf<Doom3Actor>() is { HasName: true } met ? met : null;
	}

	void Focus( Doom3Actor actor )
	{
		if ( focused == actor )
			return;
		focused = actor;
		Doom3Hud.Get( Scene )?.ShowCharacter( actor?.DisplayedName );
	}
}
