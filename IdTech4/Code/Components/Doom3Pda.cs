using IdTech4.Formats;
using IdTech4.Gui;
using Sandbox.Diagnostics;
using Sandbox.UI;

namespace IdTech4;

/// <summary>
/// The local player's PDA screen: <c>guis/pda.gui</c>, opened and closed by the PDA weapon's script (<c>openPDA</c>), as
/// the game's idPlayer does (base gamex86.dll; addresses are the game's):
/// <list type="bullet">
/// <item>Drawn full screen, not on the view model: while it's open, idPlayerView::SingleView (0x10088170) draws only the
/// PDA's GUI (0x10088281) and skips the world, the view weapon and the HUD. Here it's a screen panel over everything, the
/// 640 by 480 GUI kept at 4:3 in the middle with black either side, as dhewm3 draws it on wide screens.</item>
/// <item>Its input is the game's Weapon_GUI (0x1007a2d0) and Think (0x10083b58, 0x100838a9): mouse movement moves its
/// cursor, the attack button clicks (mouse1 down and up), the player doesn't move and the view doesn't turn
/// (UpdateViewAngles 0x10072c20). Sandbox's use clicks too (as world GUIs are clicked since G1). ESC closes it before
/// anything else hears of it (HandleESC 0x1007bdd0), and so does Sandbox's score key (Tab, Doom 3's own PDA key, impulse 19
/// 0x1007bc7f); so does pain (Think 0x100838a9: AI_PAIN).</item>
/// <item>One GUI per player, kept from one opening to the next with its saved selections (TogglePDA 0x1007b690), and
/// filled from the session's <see cref="Doom3Progression"/> as UpdatePDAInfo (0x1007ada0) fills it; the commands its
/// scripts give are the player's HandleSingleGuiCommand's (~0x1007c966: updatepda, updatepda2, close, play/stop of a
/// video or audio log).</item>
/// </list>
/// The session's first PDA opens it by itself for whoever took it (GivePDA 0x10082410), over the weapon in hand.
/// Nothing else of it is networked: other players see only the PDA held (its world model and the marine's pda torso
/// animations). It isn't the game's in multiplayer, where the game turns openPDA and the PDA key off (0x1007c2e0).
/// </summary>
public sealed class Doom3Pda : GameObjectSystem<Doom3Pda>
{
	const string GuiFile = "guis/pda.gui";

	/// <summary>The GUI's size.</summary>
	const float Width = 640, Height = 480;

	/// <summary>The height the screen panel is laid out at (<see cref="ScreenPanel.AutoScale.ConsistentHeight"/>).</summary>
	const float LayoutHeight = 1080;

	/// <summary>The cursor's size in GUI units: a menu GUI's (DrawCursor, Doom3.exe 0x53eb30: 32 for <c>menugui</c>).</summary>
	const float CursorSize = 32;

	/// <summary>What a video or audio log with none to show is shown as (UpdatePDAInfo's default).</summary>
	const string NoMedia = "sound/vo/video/welcome.tga";

	static readonly ProfileScope ScopeOpen = new( "Doom3Pda.Open" );
	static readonly ProfileScope ScopeUpdate = new( "Doom3Pda.Update" );
	static readonly ProfileScope ScopeTick = new( "Doom3Pda.Tick" );
	static readonly ProfileScope ScopeSync = new( "Doom3Pda.Sync" );
	static readonly ProfileScope ScopeInfo = new( "Doom3Pda.UpdateInfo" );

	public Doom3Pda( Scene scene ) : base( scene )
	{
		// Before Doom3GuiFocus (5) and before the player's controller reads the input.
		Listen( Stage.StartUpdate, 4, Update, "Doom3Pda" );
	}

	/// <summary>The PDA weapon whose screen is open, or null.</summary>
	Doom3Weapon openFor;

	public bool IsOpen => openFor.IsValid();

	public bool IsOpenFor( Doom3Weapon weapon ) => weapon is not null && openFor == weapon && weapon.IsValid();

	IdTech4Mount mount;
	GuiInstance gui;
	GameObject screen;
	Panel root, desktopHolder, cursor;
	GuiPanel desktop;
	int cursorType = -1;
	readonly GuiTextAtlas atlas = new();
	readonly List<GuiPanel> withText = [];
	readonly List<GuiVideo> videos = [];
	readonly GuiVideoSounds videoSounds = new();
	bool changed;

	// The screen's own state, kept between openings (the game's idPlayer +0x1358 and +0x1368..+0x1374).
	readonly HashSet<int> viewed = [];
	string savedPda = "0", savedEmail = "-1", savedVideo = "-1", savedAudio = "-1";
	bool activeEventSent;
	string pdaVideo = "", pdaVideoWave = "", pdaAudio = "";
	SoundHandle media;

	/// <summary>The map that what's playing was started on, which it ends with.</summary>
	Doom3Entity mediaWorld;

	/// <summary>
	/// Whether the HUD shows an audio log playing, which goes on with the screen closed; until when, and the map it was started
	/// on. The game posts the sign's end for the log's length and 150 ms as it starts it (0x1007ccea), and only
	/// <c>stoppdaaudio</c> takes it away sooner: a video that takes the channel over leaves it up.
	/// </summary>
	bool logShown;
	float logShownUntil;
	Doom3Entity logWorld;
	const float LogLinger = 0.15f;

	/// <summary>It's open without the PDA in hand: the first one was just taken.</summary>
	bool byItself;

	/// <summary>Until when (real time) it's to open by itself, once this machine has the store and the PDA the host gave with it.</summary>
	RealTimeUntil? openingByItself;
	const float OpeningSeconds = 5;
	int storeVersion = -1;

	float lastHealth = float.NaN;
	bool buttonDown, button2Down;

	/// <summary>
	/// The keyboard's keys that the PDA's windows take, by their s&amp;box key names: a list's up and down arrows and page up
	/// and down, an edit field's Ctrl with the up and down arrows. The others (left, right, Home, End) only move an edit
	/// field's text cursor, which a read-only one doesn't keep.
	/// </summary>
	static readonly (string Name, GuiKey Key)[] ArrowKeys = [("uparrow", GuiKey.Up), ("downarrow", GuiKey.Down), ("pgup", GuiKey.PageUp), ("pgdn", GuiKey.PageDown)];

	/// <summary>
	/// The actions the player's other code mustn't see while it's open: moving, what's in hand (which is a gun when it opened by
	/// itself), changing it and dropping it. SlotNext and SlotPrev are the wheel's by default.
	/// </summary>
	static readonly string[] Blocked = ["attack1", "attack2", "reload", "use", "jump", "duck", "run", "walk", "SlotNext", "SlotPrev",
		"Slot1", "Slot2", "Slot3", "Slot4", "Slot5", "Slot6", "Slot7", "Slot8", "Slot9", "Slot0", "invprev", "drop"];

	/// <summary>
	/// The buttons that click the screen: held as it closes, nothing hears of them until they're pressed again. The game does
	/// fire the gun in hand then (dhewm3: on the tic the PDA closes).
	/// </summary>
	static readonly string[] Clicks = ["attack1", "attack2", "use"];

	/// <summary>The GUI's time, in milliseconds.</summary>
	static float Now => Time.Now * 1000;

	/// <summary>A key to the GUI, and the commands its scripts give run. Gives whether a window took it.</summary>
	bool SendKey( GuiKey key, bool ctrl )
	{
		var (taken, commands) = gui.Key( Now, key, ctrl );
		RunCommands( commands );
		return taken;
	}

	/// <summary>openPDA: open it if it's closed, close it if it's open (TogglePDA).</summary>
	public void Toggle( Doom3Weapon weapon )
	{
		if ( IsOpenFor( weapon ) )
			Close( weapon );
		else
			Open( weapon );
	}

	/// <summary>
	/// On the host: a PDA was taken from the map (GivePDA 0x10082410), for everyone. Its owner's emails, audio logs, videos and
	/// clearance come with it, and its item's name for the doors it opens. Everyone's HUD tells of it, but in the first ten
	/// frames of a map (0x1008304e), when its start's targets give PDAs. If it's the only one, the taker's screen opens.
	/// </summary>
	internal static void Found( Doom3Progression store, IdTech4Mount game, string name, string itemName, GameObject taker )
	{
		store.GivePda( game, name, itemName );
		store.GivePdaWeapons( taker );
		if ( Doom3ScriptSystem.Get( store.Scene ) is { IsStarting: true } )
			return;
		var decl = game?.Decls.Pdas.GetValueOrDefault( Doom3Progression.PdaName( name ) );
		bool only = store.Pdas.Count == 1;
		Doom3Hud.BroadcastPda( NoColors( game?.Localize( decl?.Title ) ?? "" ), decl?.Security.Length > 0, !only && decl?.Videos.Count > 0 );
		if ( !only )
			return;
		if ( Networking.IsActive && taker.Network.Owner is { } owner && owner != Connection.Local )
		{
			using ( Rpc.FilterInclude( owner ) )
				OpenByItself();
		}
		else
			OpenByItself( store.Scene );
	}

	/// <summary>From the host, for the player who took the session's first PDA.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void OpenByItself() => OpenByItself( Game.ActiveScene );

	static void OpenByItself( Scene scene )
	{
		if ( scene is not null && !Application.IsDedicatedServer && Get( scene ) is { } pda )
			pda.openingByItself = OpeningSeconds;
	}

	/// <summary>A text without its colour codes (<c>^5</c>), as the HUD is given a PDA's name.</summary>
	static string NoColors( string text ) => System.Text.RegularExpressions.Regex.Replace( text, @"\^[0-9]", "" );

	void TryOpenByItself()
	{
		if ( openingByItself <= 0 || openFor is not null )
		{
			openingByItself = null;
			return;
		}
		if ( Doom3Progression.Get( Scene ) is not { Pdas.Count: > 0 } )
			return;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( player.IsProxy || player.Components.GetInDescendantsOrSelf<BaseInventoryComponent>()?.Items.OfType<Doom3Weapon>().FirstOrDefault( x => x.IsPda ) is not { } weapon )
				continue;
			openingByItself = null;
			byItself = true;
			Open( weapon );
			if ( openFor is null )
			{
				byItself = false;
				return;
			}
			// How to take the PDA out again.
			RunCommands( gui.NamedEvent( "showPDATip" ) );
			changed = true;
			return;
		}
	}

	void Open( Doom3Weapon weapon )
	{
		// The map's game, whose PDAs the session has, rather than that of a PDA taken along from the other.
		if ( Scene.IsEditor || weapon is null || (Doom3ScriptSystem.Get( Scene )?.AnyGame ?? weapon.Game) is not { Guis: { } resources } game )
			return;
		using var _ = ScopeOpen.Start();
		if ( openFor.IsValid() )
			Close( openFor );
		var store = Doom3Progression.Get( Scene );
		// TogglePDA (and SelectWeapon) refuse with no PDAs: the game shows its "no PDA" tip instead.
		if ( store is null || store.Pdas.Count == 0 )
		{
			// ShowTip( text_infoTitle, text_noPDA, autoHide ) of the player's entityDef (0x1007b6b0): the HUD's tip, gone after 5 s.
			var player = game.Decls?.Entities.GetValueOrDefault( "player_doommarine" );
			Doom3Hud.Get( Scene )?.ShowTip( (player is null ? null : game.Decls.ValueOf( player, "text_infoTitle" )) ?? "#str_02908",
				(player is null ? null : game.Decls.ValueOf( player, "text_noPDA" )) ?? "#str_02034", true );
			return;
		}
		if ( mount != game || gui is null )
		{
			DestroyScreen();
			mount = game;
			if ( resources.Load( GuiFile ) is not { } decl )
				return;
			gui = new GuiInstance( decl, new GuiState() ) { OnCommand = OnGuiCommand, Fonts = resources.Font };
			viewed.Clear();
			activeEventSent = false;
		}
		openFor = weapon;
		lastHealth = float.NaN;
		storeVersion = store.Version;
		buttonDown = Input.Down( "attack1" ) || Input.Down( "use", false );
		button2Down = Input.Down( "attack2" );
		BuildScreen( resources );

		// TogglePDA: the inventory's items and weapons, the saved selections, the PDA's information and the objectives, then
		// the GUI is activated.
		var state = gui.State;
		UpdateItems();
		// The GUI's weaponN are this PDA's game's slots: a weapon carried from the other game (Doom 3 and Resurrection of
		// Evil number theirs differently) counts at this game's slot for the same weapon name, or not at all.
		var owned = weapon.Inventory?.Items.OfType<Doom3Weapon>().Select( x => mount.FindWeapon( x.Definition )?.Slot ?? -1 ).ToHashSet() ?? [];
		for ( int i = 0; i < 16; i++ )
			state.Set( $"weapon{i}", owned.Contains( i ) ? "1" : "0" );
		state.Set( "listPDA_sel_0", savedPda );
		state.Set( "listPDAEmail_sel_0", savedEmail );
		state.Set( "listPDAVideo_sel_0", savedVideo );
		state.Set( "listPDAAudio_sel_0", savedAudio );
		UpdateInfo( false );
		UpdateObjectives();
		RunCommands( gui.Activate( Now, true ) );
		Doom3Hud.Get( Scene )?.PdaOpened();
		changed = true;
	}

	/// <summary>The items carried, as TogglePDA gives them (0x1007b71f on): the GUI has pictures for the first and says how many.</summary>
	void UpdateItems()
	{
		var items = Doom3Progression.Get( Scene )?.Items ?? [];
		var state = gui.State;
		state.Set( "inv_count", items.Count.ToString() );
		for ( int i = 0; i < 20; i++ )
		{
			var item = i < items.Count ? items[i] : null;
			state.Set( $"inv_name_{i}", item?.Name ?? "" );
			state.Set( $"inv_icon_{i}", item?.Icon ?? "" );
			state.Set( $"inv_text_{i}", item?.Text ?? "" );
		}
	}

	/// <summary>TogglePDA closing it: the selections are kept for next time and the GUI deactivated. What plays goes on, as in the game.</summary>
	public void Close( Doom3Weapon weapon )
	{
		if ( weapon is null || openFor != weapon )
			return;
		openFor = null;
		byItself = false;
		foreach ( var action in Clicks )
			Input.ReleaseAction( action );
		if ( gui is not null )
		{
			var state = gui.State;
			savedPda = state.Get( "listPDA_sel_0" );
			savedVideo = state.Get( "listPDAVideo_sel_0" );
			savedAudio = state.Get( "listPDAAudio_sel_0" );
			savedEmail = state.Get( "listPDAEmail_sel_0" );
			RunCommands( gui.Activate( Now, false ) );
		}
		videoSounds.Stop();
		if ( screen.IsValid() )
			screen.Enabled = false;
	}

	void Update()
	{
		if ( openFor is null && openingByItself is null && !logShown && mediaWorld is null )
			return;
		using var _ = ScopeUpdate.Start();
		UpdateMedia();
		if ( openingByItself is not null )
			TryOpenByItself();
		if ( openFor is null )
			return;
		if ( !openFor.IsValid() )
		{
			openFor = null;
			byItself = false;
			if ( screen.IsValid() && screen.Enabled )
				screen.Enabled = false;
			return;
		}
		if ( openFor.Holder is not PlayerController player || player.IsProxy || !openFor.IsActive && !byItself )
		{
			Close( openFor );
			return;
		}

		// Pain closes it (Think 0x100838a9).
		if ( player.Components.GetInDescendantsOrSelf<Component.IDamageable>() is { } vitals )
		{
			if ( vitals.Health < lastHealth )
			{
				Close( openFor );
				return;
			}
			lastHealth = vitals.Health;
		}
		// ESC (HandleESC) and the PDA key close it, and nothing else hears of them.
		if ( Input.EscapePressed || Input.Pressed( "score" ) )
		{
			Input.EscapePressed = false;
			Input.Clear( "score" );
			Close( openFor );
			return;
		}

		// The mouse moves its cursor: the game sends the mouse's movement to it (RouteGuiMouse 0x1006d7a0); here a pixel of
		// the screen moves it as far as a pixel of the drawn GUI is, as a pointer.
		var delta = Input.MouseDelta;
		float pixels = MathF.Max( Screen.Height, 1 ) / Height;
		if ( delta != Vector2.Zero )
		{
			float x = Math.Clamp( gui.CursorX + delta.x / pixels, 0, Width ), y = Math.Clamp( gui.CursorY + delta.y / pixels, 0, Height );
			RunCommands( gui.MoveMouse( Now, x - gui.CursorX, y - gui.CursorY ) );
			changed = true;
		}
		bool down = Input.Down( "attack1" ) || Input.Down( "use", false );
		if ( down != buttonDown )
		{
			RunCommands( gui.MouseButton( Now, down ) );
			changed = true;
		}
		buttonDown = down;

		// The second mouse button: a step of a scroll bar under the cursor (the slider's HandleEvent).
		bool down2 = Input.Down( "attack2" );
		if ( down2 && !button2Down && gui.MouseButton2() )
			changed = true;
		button2Down = down2;

		// The wheel and the keys go to the GUI (the game sends a focused GUI all key events): a list takes the wheel as
		// its up and down arrows, an edit field Ctrl with the up and down arrows. Nothing else hears of the wheel: no
		// changing weapons behind the PDA.
		float wheel = Input.MouseWheel.y;
		if ( wheel != 0 )
			changed |= SendKey( wheel > 0 ? GuiKey.WheelUp : GuiKey.WheelDown, false );
		bool ctrl = Input.Keyboard.Down( "ctrl" ) || Input.Keyboard.Down( "rctrl" );
		foreach ( var (name, key) in ArrowKeys )
		{
			if ( Input.Keyboard.Pressed( name ) )
				changed |= SendKey( key, ctrl );
		}

		// Nothing else of the player's moves: no walking, turning, jumping, firing or using (Think and UpdateViewAngles).
		Input.AnalogMove = default;
		Input.AnalogLook = default;
		Input.MouseDelta = default;
		Input.MouseWheel = default;
		foreach ( var action in Blocked )
			Input.Clear( action );

		// The session's store changed (a PDA found): the information again.
		if ( Doom3Progression.Get( Scene ) is { } store && store.Version != storeVersion )
		{
			storeVersion = store.Version;
			UpdateItems();
			UpdateInfo( false );
			UpdateObjectives();
			changed = true;
		}
		Draw();
	}

	// ---- Drawing

	void BuildScreen( GuiResources resources )
	{
		if ( screen.IsValid() )
		{
			screen.Enabled = true;
			return;
		}
		screen = new GameObject( true, "Doom 3 PDA screen" );
		screen.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		// Laid out 1080 high whatever it's drawn at (the engine scales it to what it renders); the GUI's 480 are scaled up to
		// that, its 640 in the middle.
		var panel = screen.AddComponent<ScreenPanel>();
		panel.AutoScreenScale = true;
		panel.ScaleStrategy = ScreenPanel.AutoScale.ConsistentHeight;
		panel.Scale = 1;
		panel.ZIndex = 10000;
		root = panel.GetPanel();
		// The world isn't drawn under it in the game: black, then the GUI at 4:3 in the middle.
		var black = new Panel();
		black.Style.Position = PositionMode.Absolute;
		black.Style.Left = black.Style.Top = 0;
		black.Style.Width = Length.Percent( 100 );
		black.Style.Height = Length.Percent( 100 );
		black.Style.BackgroundColor = Color.Black;
		black.Style.PointerEvents = PointerEvents.None;
		root.AddChild( black );
		const float scale = LayoutHeight / Height;
		desktopHolder = new Panel();
		desktopHolder.Style.Position = PositionMode.Absolute;
		desktopHolder.Style.Top = 0;
		desktopHolder.Style.Left = Length.Percent( 50 );
		desktopHolder.Style.MarginLeft = Length.Pixels( -Width * scale * 0.5f );
		desktopHolder.Style.Width = Length.Pixels( Width );
		desktopHolder.Style.Height = Length.Pixels( Height );
		desktopHolder.Style.TransformOriginX = Length.Pixels( 0 );
		desktopHolder.Style.TransformOriginY = Length.Pixels( 0 );
		var transform = new PanelTransform();
		transform.AddScale( scale );
		desktopHolder.Style.Transform = transform;
		desktopHolder.Style.OverflowX = desktopHolder.Style.OverflowY = OverflowMode.Clip;
		desktopHolder.Style.PointerEvents = PointerEvents.None;
		root.AddChild( desktopHolder );
		desktop = GuiPanel.Create( gui.Desktop, resources );
		desktopHolder.AddChild( desktop );
		cursor = null;
		cursorType = -1;
	}

	void DestroyScreen()
	{
		videoSounds.Stop();
		atlas.Dispose();
		if ( screen.IsValid() )
			screen.Destroy();
		screen = null;
		root = desktopHolder = cursor = null;
		desktop = null;
		gui = null;
	}

	void Draw()
	{
		if ( !screen.IsValid() || mount?.Guis is not { } resources )
			return;
		bool ticked;
		using ( ScopeTick.Start() )
			ticked = gui.Tick( Now );
		if ( ticked || changed )
		{
			changed = false;
			withText.Clear();
			videos.Clear();
			using ( ScopeSync.Start() )
				desktop.Sync( Vector2.Zero, new Rect( 0, 0, Width, Height ), withText, videos );
			atlas.Update( withText );
		}
		videoSounds.Update( videos, Scene.Camera?.WorldPosition ?? Vector3.Zero, 1 );
		DrawCursor( resources );
	}

	/// <summary>The cursor, drawn last while the GUI shows it: the hand over a window with onAction, else the arrow (as Doom3Gui's).</summary>
	void DrawCursor( GuiResources resources )
	{
		if ( !gui.ShowsCursor )
		{
			if ( cursor is not null )
				cursor.Style.Display = DisplayMode.None;
			return;
		}
		if ( cursor is null )
		{
			cursor = new Panel();
			cursor.Style.Position = PositionMode.Absolute;
			cursor.Style.Width = Length.Pixels( CursorSize );
			cursor.Style.Height = Length.Pixels( CursorSize );
			cursor.Style.PointerEvents = PointerEvents.None;
			cursor.Style.BackgroundSizeX = Length.Percent( 100 );
			cursor.Style.BackgroundSizeY = Length.Percent( 100 );
			desktopHolder.AddChild( cursor );
		}
		int type = gui.HandAt( gui.CursorX, gui.CursorY ) ? 1 : 0;
		if ( type != cursorType )
		{
			cursorType = type;
			cursor.Style.BackgroundImage = resources.Material( type == 1 ? "ui/assets/guicursor_hand" : "ui/assets/guicursor_arrow" )?.Layers.FirstOrDefault()?.Texture;
		}
		// DrawCursor puts the image's corner at the cursor; the screen's cursor is the pointer, so that's kept.
		cursor.Style.Display = DisplayMode.Flex;
		cursor.Style.Left = Length.Pixels( gui.CursorX );
		cursor.Style.Top = Length.Pixels( gui.CursorY );
	}

	// ---- What the GUI is given (UpdatePDAInfo 0x1007ada0, objectives 0x10070a50)

	/// <summary>The player's name, which the game's personal PDA shows (<c>ui_name</c>): the viewing player's, so it's each player's own.</summary>
	static string PlayerName => Connection.Local?.DisplayName is { Length: > 0 } name ? name : "Marine";

	static int Number( string text, int fallback ) => Lexer.TryParse( text ?? "", out float value ) ? (int)value : fallback;

	void UpdateInfo( bool updateSelections )
	{
		if ( gui is null || mount is null || Doom3Progression.Get( Scene ) is not { } store )
			return;
		using var _ = ScopeInfo.Start();
		var decls = mount.Decls;
		var state = gui.State;
		int count = store.Pdas.Count;

		// The list shows the first PDA at the top, then the newest first.
		int row = Number( state.Get( "listPDA_sel_0" ), -1 );
		if ( row < 0 )
			row = 0;
		if ( updateSelections )
		{
			state.Set( "listPDAVideo_sel_0", "0" );
			state.Set( "listPDAEmail_sel_0", "0" );
			state.Set( "listPDAAudio_sel_0", "0" );
		}
		int selected = row > 0 ? count - row : 0;
		// A load can bring fewer than were there.
		if ( selected < 0 )
		{
			selected = 0;
			state.Set( "listPDA_sel_0", "0" );
		}
		viewed.RemoveWhere( x => x >= count );
		viewed.Add( selected );
		pdaAudio = pdaVideo = pdaVideoWave = "";

		for ( int i = 0; i < 64; i++ )
			state.Set( $"listPDA_item_{i}", "" );
		for ( int i = 0; i < GuiWindow.MaxListRows; i++ )
		{
			state.Set( $"listPDAVideo_item_{i}", "" );
			state.Set( $"listPDAAudio_item_{i}", "" );
			state.Set( $"listPDAEmail_item_{i}", "" );
			state.Set( $"listPDASecurity_item_{i}", "" );
		}

		for ( int j = 0; j < count; j++ )
		{
			if ( decls.Pdas.GetValueOrDefault( store.Pdas[j] ) is not { } pda )
				continue;
			int index = j == 0 ? 0 : count - j;
			state.Set( $"listPDA_item_{index}", (j != selected && viewed.Contains( j ) ? "^8" : "") + pda.Title );

			// The first one's can be given another (idTarget_GiveSecurity); shown with it is the last that any PDA found has.
			var security = j == 0 ? store.Clearance ?? pda.Security : pda.Security;
			if ( j == selected )
				state.Set( "PDASecurityClearance", security.Length > 0 ? security : Doom3Progression.NoClearance );
			else if ( selected == 0 && security.Length > 0 )
				state.Set( "PDASecurityClearance", security );
			if ( j != selected )
				continue;

			state.Set( "pda_icon", pda.Icon );
			state.Set( "pda_id", pda.Id );
			state.Set( "pda_title", pda.Rank );
			if ( j == 0 )
			{
				if ( updateSelections || !activeEventSent )
				{
					RunCommands( gui.NamedEvent( "playerPDAActive" ) );
					state.Set( "pda_personal", "1" );
					activeEventSent = true;
				}
				// The location (the HUD's, from idLocationEntity) isn't known yet.
				state.Set( "pda_location", "" );
				state.Set( "pda_name", PlayerName );
				for ( int v = 0; v < store.Videos.Count && v < GuiWindow.MaxListRows; v++ )
					state.Set( $"listPDAVideo_item_{v}", decls.Videos.GetValueOrDefault( store.Videos[v] )?.Title ?? "" );
				int video = Number( state.Get( "listPDAVideo_sel_0" ), -1 );
				if ( video >= 0 && video < store.Videos.Count && decls.Videos.GetValueOrDefault( store.Videos[video] ) is { } disk )
				{
					pdaVideo = disk.Video;
					pdaVideoWave = disk.Sound;
					state.Set( "PDAVideoTitle", disk.Title );
					state.Set( "PDAVideoVid", disk.Video );
					state.Set( "PDAVideoIcon", disk.Preview );
					state.Set( "PDAVideoInfo", disk.Info );
				}
				else
				{
					state.Set( "PDAVideoVid", NoMedia );
					state.Set( "PDAVideoIcon", NoMedia );
					state.Set( "PDAVideoTitle", "" );
					state.Set( "PDAVideoInfo", "" );
				}
			}
			else
			{
				if ( updateSelections )
				{
					RunCommands( gui.NamedEvent( "playerPDANotActive" ) );
					state.Set( "pda_personal", "0" );
					activeEventSent = true;
				}
				state.Set( "pda_location", pda.Post );
				state.Set( "pda_name", pda.FullName );
				for ( int a = 0; a < pda.Audios.Count && a < GuiWindow.MaxListRows; a++ )
					state.Set( $"listPDAAudio_item_{a}", decls.Audios.GetValueOrDefault( pda.Audios[a] )?.Title ?? $"Audio Log {a} not found" );
				state.Set( "audioLogCount", pda.Audios.Count.ToString() );
				int audio = Number( state.Get( "listPDAAudio_sel_0" ), -1 );
				if ( audio >= 0 && audio < pda.Audios.Count && decls.Audios.GetValueOrDefault( pda.Audios[audio] ) is { } log )
				{
					pdaAudio = log.Sound;
					state.Set( "PDAAudioTitle", log.Title );
					state.Set( "PDAAudioIcon", log.Preview );
					state.Set( "PDAAudioInfo", log.Info );
				}
				else
				{
					state.Set( "PDAAudioIcon", NoMedia );
					// The game clears a misspelt name (PDAAutioTitle), so the title stays as it was.
					state.Set( "PDAAutioTitle", "" );
					state.Set( "PDAAudioInfo", "" );
				}
			}

			// The selected PDA's emails; the first one's then has those that were given to the player.
			IReadOnlyList<string> emails = j == 0 ? [.. pda.Emails, .. store.Emails] : pda.Emails;
			for ( int e = 0; e < emails.Count && e < GuiWindow.MaxListRows; e++ )
				state.Set( $"listPDAEmail_item_{e}", decls.Emails.GetValueOrDefault( emails[e] ) is { } mail ? $"{mail.From}\t{mail.Subject}\t{mail.Date}" : $"-\tEmail {e} not found\t-" );
			int email = Number( state.Get( "listPDAEmail_sel_0" ), -1 );
			if ( email >= 0 && email < emails.Count && decls.Emails.GetValueOrDefault( emails[email] ) is { } read )
			{
				state.Set( "PDAEmailTitle", read.Subject );
				state.Set( "PDAEmailText", read.Text );
			}
			else
			{
				state.Set( "PDAEmailTitle", "" );
				state.Set( "PDAEmailText", "" );
			}
		}
		if ( Number( state.Get( "listPDA_sel_0" ), -1 ) == -1 )
			state.Set( "listPDA_sel_0", "0" );
		changed = true;
	}

	/// <summary>
	/// The objectives (0x10070a50): the map's, as the objective items give them, and the mission objective,
	/// which idTarget_SetPrimaryObjective sets on the player's PDA GUI (0x10099b10).
	/// </summary>
	void UpdateObjectives()
	{
		if ( gui is null || Doom3Progression.Get( Scene ) is not { } store )
			return;
		var state = gui.State;
		state.Set( "missionobjective", store.MissionObjective );
		for ( int n = 1; n <= 3; n++ )
			state.Set( $"objective{n}", "" );
		for ( int n = 1; n <= store.Objectives.Count && n <= 3; n++ )
		{
			var (title, text, shot) = store.Objectives[n - 1];
			state.Set( $"objective{n}", "1" );
			state.Set( $"objectivetitle{n}", title );
			state.Set( $"objectivetext{n}", text );
			Doom3ObjectiveShot.Need( Scene, shot, mount?.Guis );
			state.Set( $"objectiveshot{n}", shot );
		}
	}

	// ---- Commands

	static readonly HashSet<string> reported = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The commands the GUI's scripts gave, as the player's HandleSingleGuiCommand takes them (~0x1007c966).</summary>
	void RunCommands( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) )
			return;
		foreach ( var command in text.Split( ';' ) )
		{
			var words = command.Split( (char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries );
			if ( words.Length == 0 )
				continue;
			switch ( words[0].Trim( '"' ).ToLowerInvariant() )
			{
				case "updatepda":
					UpdateInfo( true );
					break;
				case "updatepda2":
					UpdateInfo( false );
					break;
				case "close":
					if ( openFor.IsValid() )
						Close( openFor );
					break;
				// The video's material starts again from now, and its sound plays on the PDA channel.
				case "playpdavideo":
					if ( IsOpen && pdaVideo.Length > 0 )
					{
						if ( mount?.Guis?.Material( pdaVideo ) is { } material )
							foreach ( var video in material.Videos )
								video.Reset();
						// One without a sound leaves the channel as it is (0x1007cc49).
						if ( pdaVideoWave.Length > 0 )
							PlayMedia( pdaVideoWave );
					}
					break;
				case "stoppdavideo":
					if ( IsOpen && pdaVideoWave.Length > 0 )
						StopMedia();
					break;
				case "playpdaaudio":
					if ( IsOpen && pdaAudio.Length > 0 )
					{
						PlayMedia( pdaAudio );
						ShowLog( true );
						logShownUntil = Time.Now + LogLinger + (mount?.FindSoundShader( pdaAudio ) is { Files.Count: > 0 } log ? mount.SoundLength( log.Files[0] ) * 0.001f : 0);
						logWorld = Doom3ScriptSystem.Get( Scene )?.FirstWorld;
					}
					break;
				case "stoppdaaudio":
					ShowLog( false );
					StopMedia();
					break;
				default:
					if ( reported.Add( words[0] ) )
						Log.Info( $"Doom 3 PDA: '{words[0]}' isn't handled yet" );
					break;
			}
		}
	}

	/// <summary>A sound on the PDA's channel (9): one at a time, heard by this player only.</summary>
	void PlayMedia( string shader )
	{
		StopMedia();
		if ( string.IsNullOrEmpty( shader ) || Application.IsDedicatedServer || mount?.FindSound( shader ) is not { } sound )
			return;
		media = PlayLocal( sound );
		mediaWorld = Doom3ScriptSystem.Get( Scene )?.FirstWorld;
	}

	/// <summary>The HUD's sign of an audio log playing (0x1007cc76).</summary>
	void ShowLog( bool playing )
	{
		if ( !playing && !logShown )
			return;
		logShown = playing;
		Doom3Hud.Get( Scene )?.AudioLog( playing );
	}

	/// <summary>What plays goes on with the screen closed, to its end or its map's; so does the sign of an audio log.</summary>
	void UpdateMedia()
	{
		var world = Doom3ScriptSystem.Get( Scene )?.FirstWorld;
		if ( mediaWorld is not null && (!mediaWorld.IsValid() || mediaWorld != world) )
			StopMedia();
		if ( !media.IsValid() || !media.IsPlaying )
			mediaWorld = null;
		if ( logShown && (Time.Now >= logShownUntil || logWorld != world) )
			ShowLog( false );
	}

	/// <summary>
	/// A sound heard by this player alone, wherever they are, as the game's local sounds are. Sound.Play with no position
	/// plays at the world's origin and keeps its distance falloff even with no spatial blend, so the PDA's video sound
	/// (about 394 units of falloff) would be silent anywhere but near the map's origin. These are set as the engine does for a
	/// UI sound event.
	/// </summary>
	internal static SoundHandle PlayLocal( SoundEvent sound )
	{
		var handle = Sound.Play( sound );
		if ( !handle.IsValid() )
			return handle;
		handle.ListenLocal = true;
		handle.DistanceAttenuation = false;
		handle.SpacialBlend = 0;
		handle.OcclusionEnabled = false;
		handle.AirAbsorption = false;
		handle.ReverbEnabled = false;
		return handle;
	}

	void StopMedia()
	{
		if ( media.IsValid() )
			media.Stop();
		media = default;
		mediaWorld = null;
	}

	/// <summary>Script commands the GUI leaves to whoever runs it: <c>localSound</c> (heard by this player) and <c>resetCinematics</c>.</summary>
	void OnGuiCommand( GuiWindow window, GuiCommand.Other command )
	{
		if ( mount is null )
			return;
		if ( command.Name == "resetcinematics" )
		{
			if ( mount.Guis?.Material( window.Background.ReadText( window.Gui ) ) is { } material )
				foreach ( var video in material.Videos )
					video.Reset();
		}
		else if ( command.Name == "localsound" && !Application.IsDedicatedServer && command.Arguments.FirstOrDefault() is { } shader && mount.FindSound( shader ) is { } sound )
			PlayLocal( sound );
	}
}
