namespace IdTech4;

/// <summary>
/// Lets the local player use Doom 3 GUIs, whatever player the game has (its <see cref="PlayerController"/>'s eyes), as
/// idPlayer does in gamex86.dll. Everything a click or a look does goes through <see cref="Doom3Gui.Send"/>, so it
/// reaches the host and every client. It also keeps every GUI in the scene by its <see cref="Doom3Gui.Key"/>, for the
/// events that come over the network.
/// </summary>
/// <remarks>
/// From gamex86.dll:
/// <list type="bullet">
/// <item>UpdateFocus (0x100715a0): a GUI is focused when the view hits it within 80 units (0x101B0A98) and it's
/// interactive. While it's hit, the cursor is put where the view meets it every frame, and focus stays for 500 ms
/// after the view leaves it (0x10071f33).</item>
/// <item>Weapon_GUI (0x1007a2d0): in the game, while one is focused, attack doesn't fire the weapon but presses and
/// releases the GUI's first mouse button. Here Sandbox's use key presses it instead, as Sandbox's own world panels are
/// used, and attack stays the weapon's.</item>
/// </list>
/// </remarks>
public sealed class Doom3GuiFocus : GameObjectSystem<Doom3GuiFocus>, Component.INetworkListener
{
	/// <summary>
	/// On the host: someone left. The GUIs they had focused lose their focus as if their view had left them, so one they
	/// alone looked at deactivates (and that reaches every client and later joiners' history); otherwise it would stay active
	/// for everyone for good. The engine tells the scene's systems as well as its components (it indexes both).
	/// </summary>
	void Component.INetworkListener.OnDisconnected( Connection channel )
	{
		if ( channel is null || guis.Count == 0 )
			return;
		foreach ( var gui in guis.ToArray() )
			if ( gui.IsValid() )
				gui.ConnectionLeft( channel.Id );
	}

	/// <summary>How far the view reaches GUIs, in units (inches), as the game's.</summary>
	public const float Range = 80;

	/// <summary>How long focus stays after the view leaves a GUI, in seconds.</summary>
	public const float Linger = 0.5f;

	/// <summary>How many more times an unchanged cursor is sent, so windows inside windows (entered one level a move) hear of it.</summary>
	const int Repeats = 4;

	readonly List<Doom3Gui> guis = [];
	readonly Dictionary<string, Doom3Gui> byKey = [];
	Doom3Gui focused;
	RealTimeSince sinceHit;
	Vector2 lastPoint;
	int repeats;
	bool buttonDown;
	PlayerController player;

	/// <summary>On the host: GUIs with state values waiting to go to clients (see <see cref="Doom3Gui.SendStates"/>).</summary>
	readonly List<Doom3Gui> statesWaiting = [];

	public Doom3GuiFocus( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 5, Update, "Doom3GuiFocus" );
		Listen( Stage.FinishFixedUpdate, 5, SendStates, "Doom3GuiStates" );
	}

	internal void StatesWaiting( Doom3Gui gui )
	{
		if ( !statesWaiting.Contains( gui ) )
			statesWaiting.Add( gui );
	}

	static readonly Sandbox.Diagnostics.ProfileScope ScopeStates = new( "Doom3GuiFocus.SendStates" );

	/// <summary>Each fixed update, the host's message rate: every GUI's waiting state values, the latest of each name.</summary>
	void SendStates()
	{
		if ( statesWaiting.Count == 0 )
			return;
		using var _ = ScopeStates.Start();
		for ( int i = 0; i < statesWaiting.Count; i++ )
			if ( statesWaiting[i].IsValid() )
				statesWaiting[i].SendStates();
		statesWaiting.Clear();
	}

	/// <summary>On the host: the number of power cells carried changed.</summary>
	internal void PowerCellsChanged()
	{
		int count = Doom3Progression.Get( Scene )?.PowerCells ?? 0;
		foreach ( var gui in guis.ToArray() )
			if ( gui.IsValid() )
				gui.PowerCellsChanged( count );
	}

	internal void Register( Doom3Gui gui )
	{
		if ( !guis.Contains( gui ) )
			guis.Add( gui );
		byKey[gui.Key] = gui;
	}

	internal void Unregister( Doom3Gui gui )
	{
		guis.Remove( gui );
		if ( byKey.TryGetValue( gui.Key, out var found ) && found == gui )
			byKey.Remove( gui.Key );
		if ( focused == gui )
			focused = null;
	}

	/// <summary>A GUI by its key, as events over the network name it.</summary>
	public Doom3Gui Find( string key ) => key is not null && byKey.TryGetValue( key, out var gui ) && gui.IsValid() ? gui : null;

	/// <summary>Every GUI in the scene, by key, for what the host gives clients that join.</summary>
	internal IEnumerable<Doom3Gui> All => byKey.Values;

	/// <summary>The GUI the local player has focused, if any.</summary>
	public Doom3Gui Focused => focused;

	internal PlayerController LocalPlayer()
	{
		if ( player.IsValid() && !player.IsProxy )
			return player;
		player = null;
		foreach ( var candidate in Scene.GetAllComponents<PlayerController>() )
			if ( !candidate.IsProxy )
				return player = candidate;
		return null;
	}

	void Update()
	{
		if ( Scene.IsEditor || guis.Count == 0 && focused is null )
			return;
		// The PDA's screen takes the player's clicks instead (the game's weapon update: the PDA's GUI if it's open, else the
		// focused one, gamex86.dll ~0x1007a5bd).
		if ( Doom3Pda.Get( Scene ) is { IsOpen: true } )
		{
			Unfocus();
			buttonDown = false;
			return;
		}
		var local = LocalPlayer();
		bool down = Input.Down( "use", false );

		Doom3Gui hit = null;
		Vector2 point = default;
		if ( local.IsValid() )
		{
			var eye = local.EyePosition;
			var direction = local.EyeAngles.Forward;
			float nearest = float.MaxValue;
			foreach ( var gui in guis )
			{
				if ( !gui.IsValid() || !gui.Active || !gui.Trace( eye, direction, Range, out float distance, out var at ) || distance >= nearest )
					continue;
				if ( !gui.CanFocus )
					continue;
				nearest = distance;
				hit = gui;
				point = at;
			}
		}

		if ( hit is not null )
		{
			if ( hit != focused )
			{
				// The game never deactivates a GUI the view goes straight from to another; here it does, as GUIs are
				// shared and stay active while anyone has them focused.
				Unfocus();
				focused = hit;
				focused.LocallyFocused = true;
				repeats = 0;
				// As the game: the cursor first, then the GUI's activation.
				focused.Send( Doom3GuiEvent.Cursor, point.x, point.y );
				focused.Send( Doom3GuiEvent.Focus, on: true );
				lastPoint = point;
			}
			else if ( point.Distance( lastPoint ) > 0.25f || repeats < Repeats )
			{
				repeats = point.Distance( lastPoint ) > 0.25f ? 0 : repeats + 1;
				lastPoint = point;
				focused.Send( Doom3GuiEvent.Cursor, point.x, point.y );
			}
			focused.LocalCursor = point;
			sinceHit = 0;
		}
		else if ( focused is not null && (sinceHit > Linger || !focused.IsValid() || !local.IsValid()) )
		{
			Unfocus();
		}

		if ( focused.IsValid() )
		{
			// With where this player's cursor is: the host's GUI is shared, and its cursor is wherever the last player to
			// send one pointed (one holding still stops sending after a few repeats), so the host puts it here first.
			if ( down != buttonDown )
				focused.Send( Doom3GuiEvent.Button, focused.LocalCursor.x, focused.LocalCursor.y, on: down );
			// Use clicks the GUI, so it doesn't also reach Sandbox's own use.
			Input.Clear( "use" );
		}
		buttonDown = down;
	}

	void Unfocus()
	{
		if ( focused.IsValid() )
		{
			focused.LocallyFocused = false;
			focused.Send( Doom3GuiEvent.Focus, on: false );
		}
		focused = null;
	}
}
