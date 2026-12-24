using IdTech4.Formats;
using IdTech4.Gui;
using Sandbox.Diagnostics;
using Sandbox.UI;

namespace IdTech4;

/// <summary>
/// The notices of the game's HUD (<c>guis/hud.gui</c>, base and Resurrection of Evil's own), over the local player's screen:
/// objectives, tips, radio chatter, audio logs, what's been picked up and the air indicator, and nothing else of it. Sandbox's HUD keeps health, armor, ammo,
/// the weapons and the crosshair, so the GUI's readouts, weapon icons, lines and soul cube pulse are neither drawn nor run.
/// From base gamex86.dll (addresses are the game's):
/// <list type="bullet">
/// <item>Objectives (idObjective 0x1004ba70, idObjectiveComplete 0x1004b0f0): the state is set and <c>newObjective</c> or
/// <c>newObjectiveComplete</c> raised; from 2 s on, the notice closes (<c>closeObjective</c>) once the player is more than 64
/// units from where they were then, looked at every 100 ms.</item>
/// <item>Tips (idTarget_Tip 0x1009a1e0, the player's ShowTip 0x1006dbd0): one at a time; a map tip that finds one up comes
/// again 5.1 s later. It closes (<c>tipWindowDown</c>) once the player is more than 96 units from where they were 2 s in; the
/// player's own tips (no PDA) close after 5 s.</item>
/// <item>Attack (FireWeapon 0x10079299) closes the tip and the objective notice; in a map with <c>no_Weapons</c> only the tip
/// (0x1007a555).</item>
/// <item>Radio (idFuncRadioChatter 0x10054dd0): <c>radioChatterUp</c> and the chatter heard as the player's own, then
/// <c>radioChatterDown</c> (see <see cref="Doom3RadioChatter"/>).</item>
/// <item>Air (UpdateAir 0x10073490): <c>noAir</c> and <c>Air</c> as the player goes airless and comes out, <c>player_air</c>
/// and <c>updateArmorHealthAir</c> as it changes (<see cref="Doom3Air.LocalAirPercent"/>).</item>
/// <item>Pickups: the names (AddPickupName 0x1007ef30, UpdateHud 0x10083420: <c>itemPickup1</c> to <c>5</c>), an item to
/// carry (<c>invPickup</c>), PDAs, video disks, emails and security (GivePDA 0x10082410 and the rest, see
/// <see cref="Doom3Progression"/>). Opening the PDA takes the icons for a new PDA and video away (TogglePDA 0x1007b690).</item>
/// <item>Audio logs (<c>audioLogUp</c>, <c>audioLogDown</c>), which go on with the PDA closed (<see cref="Doom3Pda"/>).</item>
/// <item>Characters' names (UpdateFocus 0x10071fec): <c>npc</c> and <c>showNPC</c>, or <c>hideNPC</c> once the player looks
/// away (<see cref="Doom3Talk"/>). Resurrection of Evil's also has what can be done, <c>npc_action</c> (d3xp 0x1007ee40).</item>
/// </list>
/// Map events and what's found for the session reach every machine (the host broadcasts them), and each machine's notice is
/// its own player's: their movement and attack close it. A player's air is theirs, and so are the names of the health,
/// armor, ammo and weapons they pick up. It does nothing at all until a Doom 3 map is in the scene, and
/// isn't drawn while the PDA is open (the game draws only the PDA then).
/// </summary>
public sealed class Doom3Hud : GameObjectSystem<Doom3Hud>
{
	const string GuiFile = "guis/hud.gui";
	const float Width = 640, Height = 480;
	const float LayoutHeight = 1080;

	/// <summary>
	/// The windows drawn that are only visible while they show something: the air indicator, the radio, an audio log, the two
	/// objective boxes, the icons for a new PDA and video, and the tip.
	/// </summary>
	static readonly string[] Drawn = ["AirWin", "RadioWin", "AudioWin", "ObjPopBox", "ObjPopBoxC", "NewPDAVis", "NewVidVis", "TipPopBox"];

	/// <summary>
	/// The windows drawn that are always visible, and see-through but while a timeline runs (see <see cref="Raise"/>): an item
	/// to carry, the names of what's picked up, the boxes and texts of a new PDA, email, security and video, and whom the
	/// player looks at.
	/// </summary>
	static readonly string[] DrawnWhileBusy =
	[
		"InvItem", "ItemPickup1", "ItemPickup2", "ItemPickup3", "ItemPickup4", "ItemPickup5",
		"PDABox1", "PDABox2", "PDABox1alt", "PDABox2alt", "PDABox3", "PDABox4", "PDABox5", "PDANameDone", "PDANewMail",
		"PDAName1a", "PDAName1", "PDAName2a", "PDAName2", "PDAName3a", "PDAName3",
		"VidBox1", "VidBox2", "VidBox3", "VidBox4", "VidNameDone", "VidName1a", "VidName1",
		"NPCName2a", "NPCName2", "NPCName1a", "NPCName1",
	];

	/// <summary>The windows that only run the notices' timelines (the named events reset them), which are run but not drawn.</summary>
	static readonly string[] Timelines = ["tipWindow", "tipWindow2", "animNewUp", "animObjDown", "animComUp", "animPDA", "SecOnly", "animNewMail", "animVid"];

	/// <summary>
	/// How long the timelines that an event starts run, in seconds. Others get <see cref="NoticeSeconds"/> (animObjDown waits
	/// for objdone, then runs 600 ms).
	/// </summary>
	static float SecondsOf( string notice ) => notice switch
	{
		"pdaPickup" => 9,
		"videoPickup" => 8,
		"invPickup" or "securityPickup" => 4,
		_ => NoticeSeconds,
	};

	const float NoticeSeconds = 3;

	/// <summary>How far the player moves before an objective notice closes, and a map tip (0x1004ab70, 0x10096f64).</summary>
	const float ObjectiveReach = 64, TipReach = 96;

	static readonly ProfileScope ScopeUpdate = new( "Doom3Hud.Update" );
	static readonly ProfileScope ScopeTick = new( "Doom3Hud.Tick" );
	static readonly ProfileScope ScopeSync = new( "Doom3Hud.Sync" );

	public Doom3Hud( Scene scene ) : base( scene )
	{
		// After the PDA (4), which takes the attack button while it's open.
		Listen( Stage.StartUpdate, 6, Update, "Doom3Hud" );
	}

	IdTech4Mount mount;
	Doom3Entity world;
	GuiInstance gui;
	bool failed;
	GameObject screen;
	Panel holder;
	readonly List<GuiPanel> panels = [];
	/// <summary>Those of <see cref="panels"/> that say by being visible that there's something to show.</summary>
	readonly List<GuiWindow> showing = [];
	readonly GuiTextAtlas atlas = new();
	readonly List<GuiPanel> withText = [];
	readonly List<GuiVideo> videos = [];
	bool changed;
	Vector2 laidOutFor;

	/// <summary>Until when (real time) the GUI is run even with nothing shown, for timelines that a notice has just started.</summary>
	RealTimeUntil busy;

	// The notices' state, each the local player's (the game's idPlayer +0x1CD8 and +0x1CD9).
	bool tipUp, objectiveUp, airShown, characterShown;
	int airPercent = -1;
	bool airEventAgain;
	/// <summary>A watch for the player's moving away: from when (game time, ms) it takes their place, then looks every 100 ms.</summary>
	sealed class Watch
	{
		public int From;
		public bool Placed;
		public Vector3 At;
		public int Next;
		public float Reach;
	}
	Watch tipWatch, objectiveWatch;
	/// <summary>When the player's own tip closes (hideTip, 5 s), game time; -1 for none.</summary>
	int tipHideAt = -1;
	/// <summary>Map tips that found one up, to come again then (idTarget_Tip posts its activate for 5.1 s).</summary>
	readonly List<(int Due, string Title, string Text)> waitingTips = [];
	SoundHandle radio;

	/// <summary>
	/// The HUD for the scene's Doom 3 map, made as it's first needed: its update, or a notice from the host that comes
	/// before that (the start's targets run in the map's first frame). Gives the GUI's resources, null with no map.
	/// </summary>
	GuiResources Ready()
	{
		if ( Application.IsDedicatedServer || Scene.IsEditor )
			return null;
		var first = Doom3ScriptSystem.Get( Scene )?.FirstWorld;
		if ( first is null || first.Game is not { Guis: { } resources } game )
		{
			if ( gui is not null || failed )
				Reset();
			return null;
		}
		// A new map, or the other game's: a new HUD, with nothing up (the game's player and HUD are made again).
		if ( first != world || game != mount )
		{
			Reset();
			world = first;
			mount = game;
		}
		if ( gui is null && (failed || !Build( resources )) )
			return null;
		return resources;
	}

	void Update()
	{
		if ( Application.IsDedicatedServer || Scene.IsEditor || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		if ( scripts.FirstWorld is null && gui is null && !failed )
			return;
		using var _ = ScopeUpdate.Start();
		var resources = Ready();
		UpdateFade();
		if ( resources is null )
			return;

		int now = scripts.GameTime;
		UpdateAir();
		UpdateNotices( now );

		if ( IsUnderPda )
		{
			// Its time stands still until it's drawn again, when all that was due is run at once (dhewm3: the first PDA's notice
			// goes on from its middle as the PDA is closed).
			if ( screen.IsValid() && screen.Enabled )
				screen.Enabled = false;
			if ( busy > 0 )
				busy = busy + RealTime.Delta;
			return;
		}
		bool shown = AnythingShown();
		if ( !shown && busy <= 0 )
		{
			if ( screen.IsValid() && screen.Enabled )
				screen.Enabled = false;
			return;
		}
		Draw( resources );
	}

	/// <summary>Whether the PDA's screen is over it, when the game doesn't draw it.</summary>
	bool IsUnderPda => Doom3Pda.Get( Scene )?.IsOpen ?? false;

	bool AnythingShown()
	{
		if ( characterShown )
			return true;
		foreach ( var window in showing )
			if ( window.Visible[0] != 0 )
				return true;
		return false;
	}

	// ---- Building

	bool Build( GuiResources resources )
	{
		if ( resources.Load( GuiFile ) is not { } decl )
		{
			failed = true;
			return false;
		}
		gui = new GuiInstance( decl, new GuiState() ) { OnCommand = OnGuiCommand, Fonts = resources.Font };
		var keep = new HashSet<string>( [.. Drawn, .. DrawnWhileBusy, .. Timelines], StringComparer.OrdinalIgnoreCase );
		foreach ( var window in gui.Desktop.Children )
			window.Skipped = !keep.Contains( window.Name );
		// What updateArmorHealthAir reads besides the air: unset, they'd read 0 and take its dead player's branches.
		gui.State.Set( "player_health", "100" );
		gui.State.Set( "player_armor", "0" );
		gui.State.Set( "player_air", "100" );

		screen = new GameObject( true, "Doom 3 HUD" );
		screen.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		var panel = screen.AddComponent<ScreenPanel>();
		panel.AutoScreenScale = true;
		panel.ScaleStrategy = ScreenPanel.AutoScale.ConsistentHeight;
		panel.Scale = 1;
		// Under the PDA's screen (10000).
		panel.ZIndex = 9000;
		var root = panel.GetPanel();
		holder = new Panel();
		holder.Style.Position = PositionMode.Absolute;
		holder.Style.Left = holder.Style.Top = 0;
		holder.Style.Width = Length.Pixels( Width );
		holder.Style.Height = Length.Pixels( Height );
		holder.Style.TransformOriginX = Length.Pixels( 0 );
		holder.Style.TransformOriginY = Length.Pixels( 0 );
		holder.Style.OverflowX = holder.Style.OverflowY = OverflowMode.Clip;
		holder.Style.PointerEvents = PointerEvents.None;
		root.AddChild( holder );
		laidOutFor = default;
		foreach ( var window in gui.Desktop.Children )
		{
			bool shows = Drawn.Contains( window.Name, StringComparer.OrdinalIgnoreCase );
			if ( !shows && !DrawnWhileBusy.Contains( window.Name, StringComparer.OrdinalIgnoreCase ) )
				continue;
			var made = GuiPanel.Create( window, resources );
			panels.Add( made );
			holder.AddChild( made );
			if ( shows )
				showing.Add( window );
		}
		screen.Enabled = false;
		changed = true;
		return true;
	}

	void Reset()
	{
		atlas.Dispose();
		if ( screen.IsValid() )
			screen.Destroy();
		screen = null;
		holder = null;
		panels.Clear();
		showing.Clear();
		gui = null;
		failed = false;
		world = null;
		mount = null;
		tipUp = objectiveUp = airShown = characterShown = false;
		airPercent = -1;
		airEventAgain = false;
		tipWatch = objectiveWatch = null;
		tipHideAt = -1;
		waitingTips.Clear();
		pickups.Clear();
		pickupSlot = 1;
		nextPickup = 0;
		StopRadio();
		EndFade();
	}

	// ---- Drawing

	void Draw( GuiResources resources )
	{
		if ( !screen.IsValid() )
			return;
		if ( !screen.Enabled )
			screen.Enabled = true;
		// The game draws the 640 by 480 HUD over the whole view, stretched to its shape.
		var size = Screen.Size;
		if ( size != laidOutFor && size.y > 0 )
		{
			laidOutFor = size;
			var transform = new PanelTransform();
			transform.AddScale( new Vector3( LayoutHeight * size.x / size.y / Width, LayoutHeight / Height, 1 ) );
			holder.Style.Transform = transform;
		}
		bool ticked;
		using ( ScopeTick.Start() )
			ticked = gui.Tick( Time.Now * 1000 );
		if ( ticked && airEventAgain )
		{
			airEventAgain = false;
			gui.NamedEvent( "updateArmorHealthAir" );
			changed = true;
		}
		if ( !ticked && !changed )
			return;
		changed = false;
		withText.Clear();
		videos.Clear();
		using ( ScopeSync.Start() )
		{
			var whole = new Rect( 0, 0, Width, Height );
			foreach ( var panel in panels )
				panel.Sync( Vector2.Zero, whole, withText, videos );
		}
		atlas.Update( withText );
	}

	void Raise( string name )
	{
		if ( gui is null )
			return;
		// It rests here while nothing is up, where the game draws it every frame: what the event starts begins now.
		if ( !IsUnderPda )
			gui.Tick( Time.Now * 1000 );
		gui.NamedEvent( name );
		changed = true;
		busy = MathF.Max( busy, SecondsOf( name ) );
	}

	/// <summary><c>localSound</c>: heard by this player alone. The HUD gives no other commands that matter here.</summary>
	void OnGuiCommand( GuiWindow window, GuiCommand.Other command )
	{
		if ( mount is not null && command.Name == "localsound" && command.Arguments.FirstOrDefault() is { } shader && mount.FindSound( shader ) is { } sound )
			Doom3Pda.PlayLocal( sound );
	}

	// ---- Fades

	/// <summary>The screen over which a fade is drawn, while there's one.</summary>
	GameObject fadeScreen;
	Panel fadePanel;
	Vector4 fadeFrom, fadeTo;
	float fadeStart, fadeSeconds;

	/// <summary>
	/// A map script fading the screen (sys.fadeOut and sys.fadeIn), over everything: the view, the HUD and the PDA. From
	/// dhewm3's captures: the colour and how much of it there is go straight from what's on the screen to
	/// <paramref name="color"/> and <paramref name="alpha"/>; with nothing on it, from black that's as far from there as can
	/// be, so a fade in starts out black though nothing had faded out. That's also what a player gets who joined or loaded
	/// after the fade out: they see the view until the fade in.
	/// </summary>
	void Fade( Vector3 color, float alpha, float seconds )
	{
		if ( Ready() is null )
			return;
		var now = FadeNow;
		fadeFrom = fadeScreen.IsValid() && now.w > 0 ? now : new Vector4( 0, 0, 0, 1 - alpha );
		fadeTo = new Vector4( color.x, color.y, color.z, alpha );
		fadeStart = Time.Now;
		fadeSeconds = seconds;
		UpdateFade();
	}

	Vector4 FadeNow => fadeSeconds <= 0 ? fadeTo : Vector4.Lerp( fadeFrom, fadeTo, Math.Clamp( (Time.Now - fadeStart) / fadeSeconds, 0, 1 ) );

	void UpdateFade()
	{
		if ( fadeScreen is null && fadeTo.w <= 0 && fadeFrom.w <= 0 )
			return;
		var now = FadeNow;
		if ( now.w <= 0 && fadeTo.w <= 0 )
		{
			EndFade();
			return;
		}
		if ( !fadeScreen.IsValid() )
		{
			fadeScreen = new GameObject( true, "Doom 3 fade" );
			fadeScreen.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
			var screenPanel = fadeScreen.AddComponent<ScreenPanel>();
			// Over the PDA's screen (10000).
			screenPanel.ZIndex = 11000;
			fadePanel = new Panel();
			fadePanel.Style.Position = PositionMode.Absolute;
			fadePanel.Style.Left = fadePanel.Style.Top = 0;
			fadePanel.Style.Width = fadePanel.Style.Height = Length.Percent( 100 );
			fadePanel.Style.PointerEvents = PointerEvents.None;
			screenPanel.GetPanel().AddChild( fadePanel );
		}
		// The game mixes what's on the screen as it's displayed, the UI in linear light. What alpha leaves as much of the view
		// depends on how bright it is, as sRGB isn't a plain power: 1.8 is right for a level of 60 of 255, and Doom 3's views
		// are dark. The games' scripts only fade to and from black; another colour would look stronger than there.
		fadePanel.Style.BackgroundColor = new Color( now.x, now.y, now.z, 1 - MathF.Pow( 1 - Math.Clamp( now.w, 0, 1 ), 1.8f ) );
	}

	void EndFade()
	{
		if ( fadeScreen.IsValid() )
			fadeScreen.Destroy();
		fadeScreen = null;
		fadePanel = null;
		fadeFrom = fadeTo = default;
	}

	// ---- Air

	void UpdateAir()
	{
		int percent = Doom3Air.LocalAirPercent;
		if ( percent != airPercent )
		{
			airPercent = percent;
			gui.State.Set( "player_air", percent.ToString() );
			Raise( "updateArmorHealthAir" );
			// The event's ifs read the values the GUI last worked out (GuiInstance.RegisterOwner), so a value just set is
			// seen after a tick. The game raises it every frame (UpdateHudStats, 0x10078e9a), so it's a frame late there;
			// here it's raised once more after the next tick.
			airEventAgain = true;
		}
		bool airless = Doom3Air.LocalAirless;
		if ( airless != airShown )
		{
			airShown = airless;
			Raise( airless ? "noAir" : "Air" );
		}
	}

	// ---- Notices

	PlayerController LocalPlayer()
	{
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			if ( player.IsValid() && !player.IsProxy )
				return player;
		return null;
	}

	void UpdateNotices( int now )
	{
		UpdatePickups( now );
		if ( waitingTips.Count > 0 )
		{
			for ( int i = 0; i < waitingTips.Count; i++ )
			{
				if ( waitingTips[i].Due > now )
					continue;
				var (_, title, text) = waitingTips[i];
				waitingTips.RemoveAt( i-- );
				MapTip( title, text, now );
			}
		}
		if ( tipHideAt >= 0 && now >= tipHideAt )
		{
			tipHideAt = -1;
			HideTip();
		}
		if ( tipWatch is null && objectiveWatch is null && !tipUp && !objectiveUp )
			return;

		// Attack (FireWeapon): the tip goes, and the objective notice unless the map has no weapons. Not while the PDA has the
		// button, nor while a world GUI is focused: the player's think skips FireWeapon while its focus GUI (+0x1838) is set
		// (gamex86.dll 0x1007a181).
		if ( Input.Pressed( "attack1" ) && !(Doom3Pda.Get( Scene )?.IsOpen ?? false) && Doom3GuiFocus.Get( Scene )?.Focused is null )
		{
			if ( tipUp )
				HideTip();
			if ( objectiveUp && !NoWeapons )
				HideObjective();
		}
		if ( tipWatch is null && objectiveWatch is null )
			return;
		var player = LocalPlayer();
		if ( player is null )
			return;
		if ( Moved( tipWatch, player.WorldPosition, now ) )
		{
			tipWatch = null;
			HideTip();
		}
		if ( Moved( objectiveWatch, player.WorldPosition, now ) )
		{
			objectiveWatch = null;
			HideObjective();
		}
	}

	bool NoWeapons => world is not null && Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( world, "no_Weapons" ), true ) != 0;

	/// <summary>
	/// The game's <c>&lt;getplayerpos&gt;</c> and the 100 ms looks after it: its place is taken when it's due, and from 100 ms
	/// later it's whether the player is more than its reach from there (squared distance against the reach, as the game's
	/// length of the difference is).
	/// </summary>
	static bool Moved( Watch watch, Vector3 position, int now )
	{
		if ( watch is null || now < watch.From )
			return false;
		if ( !watch.Placed )
		{
			watch.Placed = true;
			watch.At = position;
			watch.Next = now + 100;
			return false;
		}
		if ( now < watch.Next )
			return false;
		watch.Next = now + 100;
		return (position - watch.At).Length > watch.Reach;
	}

	static Watch WatchFrom( int now, float reach ) => new() { From = now + 2000, Reach = reach };

	/// <summary>An objective given or done (idObjective or idObjectiveComplete was activated on the host).</summary>
	void Objective( bool complete, string title, string text, string shot )
	{
		if ( Ready() is not { } resources || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		var state = gui.State;
		if ( !complete )
		{
			Doom3ObjectiveShot.Need( Scene, shot, resources );
			state.Set( "screenshot", shot );
		}
		state.Set( "objective", complete ? "2" : "1" );
		state.Set( "objectivetext", text );
		state.Set( "objectivetitle", title );
		// GiveObjective and CompleteObjective raise it twice (0x1008174e and 0x1008176d); the second changes nothing.
		Raise( complete ? "newObjectiveComplete" : "newObjective" );
		objectiveUp = true;
		objectiveWatch = WatchFrom( scripts.GameTime, ObjectiveReach );
	}

	void HideObjective()
	{
		objectiveUp = false;
		objectiveWatch = null;
		Raise( "closeObjective" );
	}

	/// <summary>A map's tip (idTarget_Tip): with one up already it comes again 5.1 s later.</summary>
	void MapTip( string title, string text, int now )
	{
		if ( Ready() is null )
			return;
		if ( tipUp )
		{
			waitingTips.Add( (now + 5100, title, text) );
			return;
		}
		if ( ShowTip( title, text, false ) )
			tipWatch = WatchFrom( now, TipReach );
	}

	/// <summary>
	/// The player's ShowTip: nothing if a tip is up; otherwise the tip and its title, <c>tipWindowUp</c>, and with
	/// <paramref name="hidesItself"/> it goes after 5 s. Gives whether it showed.
	/// </summary>
	public bool ShowTip( string title, string text, bool hidesItself )
	{
		if ( Ready() is null || tipUp || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return false;
		gui.State.Set( "tip", text ?? "" );
		gui.State.Set( "tiptitle", title ?? "" );
		Raise( "tipWindowUp" );
		tipUp = true;
		tipHideAt = hidesItself ? scripts.GameTime + 5000 : -1;
		return true;
	}

	void HideTip()
	{
		tipUp = false;
		tipWatch = null;
		tipHideAt = -1;
		Raise( "tipWindowDown" );
	}

	// ---- Pickups

	/// <summary>The names of what's been picked up that are still to be shown, in order.</summary>
	readonly List<(string Name, string Icon)> pickups = [];
	/// <summary>Which of the HUD's five places the next goes in, and the game time (ms) from which it may.</summary>
	int pickupSlot = 1, nextPickup;

	/// <summary>AddPickupName: nothing if it's the last one waiting (ignoring case).</summary>
	void AddPickup( string name, string icon )
	{
		if ( Ready() is null || string.IsNullOrEmpty( name ) || pickups.Count > 0 && string.Equals( pickups[^1].Name, name, StringComparison.OrdinalIgnoreCase ) )
			return;
		pickups.Add( (name, icon) );
	}

	/// <summary>
	/// The names waiting (UpdateHud): all of them at once, each in the next of the five places, which the GUI has make room;
	/// then none for 400 ms, and after 2 s without any it starts at the first place again.
	/// </summary>
	void UpdatePickups( int now )
	{
		if ( pickups.Count == 0 || now <= nextPickup )
			return;
		if ( nextPickup != 0 && now - nextPickup > 2000 )
			pickupSlot = 1;
		foreach ( var (name, icon) in pickups )
		{
			gui.State.Set( $"itemtext{pickupSlot}", name );
			gui.State.Set( $"itemicon{pickupSlot}", icon );
			Raise( $"itemPickup{pickupSlot}" );
			// After the fifth the game's wait ends 2 s after a time it never sets, so there's none.
			if ( ++pickupSlot > 5 )
				(pickupSlot, nextPickup) = (1, 2000);
			else
				nextPickup = now + 400;
		}
		pickups.Clear();
	}

	/// <summary>An item to carry: its picture in the middle left, and its name.</summary>
	void Carried( string name, string icon )
	{
		if ( Ready() is null )
			return;
		AddPickup( name, icon );
		gui.State.Set( "itemicon", icon );
		Raise( "invPickup" );
	}

	/// <summary>A PDA: whose, whether it opens anything (<c>pda_security</c>), and whether videos came with it.</summary>
	void Pda( string name, bool security, bool videos )
	{
		if ( Ready() is null )
			return;
		gui.State.Set( "pda", "1" );
		gui.State.Set( "pda_text", name );
		gui.State.Set( "pda_security", security ? "1" : "0" );
		Raise( "pdaPickup" );
		if ( videos )
			Raise( "videoPickup" );
	}

	/// <summary>Something else for the PDA: the event that tells of it.</summary>
	void Found( string notice )
	{
		if ( Ready() is null )
			return;
		if ( notice == "securityPickup" )
			gui.State.Set( "pda_security", "1" );
		Raise( notice );
	}

	/// <summary>The PDA was opened: what's new on it is seen.</summary>
	internal void PdaOpened()
	{
		if ( Ready() is null )
			return;
		Raise( "pdaPickupHide" );
		Raise( "videoPickupHide" );
	}

	/// <summary>The name of the character that the player looks at now, or null for none.</summary>
	internal void ShowCharacter( string name )
	{
		if ( name is null ? gui is null : Ready() is null )
			return;
		characterShown = name is not null;
		gui.State.Set( "npc", name ?? "" );
		gui.State.Set( "npc_action", name is null ? "" : mount.Localize( "#str_02036" ) );
		Raise( characterShown ? "showNPC" : "hideNPC" );
	}

	/// <summary>An audio log started or stopped playing.</summary>
	internal void AudioLog( bool playing )
	{
		// The end of a map stops one, and its HUD is gone or going.
		if ( playing ? Ready() is not null : gui is not null )
			Raise( playing ? "audioLogUp" : "audioLogDown" );
	}

	void Radio( bool up, IdTech4Mount game, string shader, string file )
	{
		if ( Ready() is null )
			return;
		Raise( up ? "radioChatterUp" : "radioChatterDown" );
		if ( up )
			PlayRadio( game, shader, file );
	}

	/// <summary>
	/// The chatter on the player's radio channel (11): heard as their own, the file the host chose at the shader's volume. A
	/// new one takes the channel over.
	/// </summary>
	void PlayRadio( IdTech4Mount game, string shader, string file )
	{
		StopRadio();
		if ( game?.FindSoundShader( shader ) is not { } decl || game.SoundFileFor( file, false ) is not { } sound )
			return;
		var handle = Sound.PlayFile( sound );
		if ( !handle.IsValid() )
			return;
		handle.ListenLocal = true;
		handle.DistanceAttenuation = false;
		handle.SpacialBlend = 0;
		handle.OcclusionEnabled = false;
		handle.AirAbsorption = false;
		handle.ReverbEnabled = false;
		handle.Volume = Sounds.SoundEmitterState.Gain( decl.Volume );
		radio = handle;
	}

	void StopRadio()
	{
		if ( radio.IsValid() )
			radio.Stop();
		radio = default;
	}

	// ---- From the host, for every machine

	static Doom3Hud Here => Game.ActiveScene is { } scene ? Get( scene ) : null;

	/// <summary>An objective given (<paramref name="complete"/> false) or done, for everyone's HUD.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastObjective( bool complete, string title, string text, string shot ) =>
		Here?.Objective( complete, title ?? "", text ?? "", shot ?? "" );

	/// <summary>A map script's fade, for everyone's screen (see <see cref="Fade"/>).</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastFade( Vector3 color, float alpha, float seconds ) => Here?.Fade( color, alpha, seconds );

	/// <summary>A map's tip, for everyone's HUD.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastTip( string title, string text )
	{
		if ( Here is { } hud && Doom3ScriptSystem.Get( hud.Scene ) is { } scripts )
			hud.MapTip( title ?? "", text ?? "", scripts.GameTime );
	}

	/// <summary>An item to carry, for everyone's HUD: the session's.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastCarried( string name, string icon ) => Here?.Carried( name ?? "", icon ?? "" );

	/// <summary>A PDA found, for everyone's HUD.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastPda( string name, bool security, bool videos ) => Here?.Pda( name ?? "", security, videos );

	/// <summary>A video, an email or security, for everyone's HUD: the event that tells of it.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastFound( string notice ) => Here?.Found( notice ?? "" );

	/// <summary>A player's own tip, which goes by itself, on everyone's HUD: it's about something of the session's.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastPlayerTip( string title, string text ) => Here?.ShowTip( title ?? "", text ?? "", true );

	/// <summary>The name of something picked up, for whoever the call goes to (see <see cref="TellPickup"/>).</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastPickup( string name, string icon ) => Here?.AddPickup( name ?? "", icon ?? "" );

	/// <summary>On the host: the name of what a player picked up for themselves, on their HUD.</summary>
	internal static void TellPickup( GameObject player, string name, string icon )
	{
		if ( string.IsNullOrEmpty( name ) || !player.IsValid() )
			return;
		if ( Networking.IsActive && player.Network.Owner is { } owner && owner != Connection.Local )
		{
			using ( Rpc.FilterInclude( owner ) )
				BroadcastPickup( name, icon ?? "" );
		}
		else
			Get( player.Scene )?.AddPickup( name, icon ?? "" );
	}

	/// <summary>Radio chatter starting (with the shader and the file the host chose) or over, for everyone's HUD.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	internal static void BroadcastRadio( bool up, string mount, string shader, string file ) =>
		Here?.Radio( up, Sandbox.Mounting.Directory.Get( mount ) as IdTech4Mount, shader ?? "", file ?? "" );
}
