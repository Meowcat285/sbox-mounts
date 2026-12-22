using System.Text.Json.Nodes;
using IdTech4.Formats;
using IdTech4.Gui;
using IdTech4.Scripting;
using Sandbox.Diagnostics;
using Sandbox.UI;

namespace IdTech4;

/// <summary>What happens to a GUI, sent to the host and from it to everyone (see <see cref="Doom3Gui"/>).</summary>
public enum Doom3GuiEvent
{
	/// <summary>The cursor was put at (X, Y) in the GUI's 640 by 480.</summary>
	Cursor,
	/// <summary>The first mouse button went down (On) or up.</summary>
	Button,
	/// <summary>A player started (On) or stopped looking at it.</summary>
	Focus,
	/// <summary>Its entity was triggered.</summary>
	Trigger,
	/// <summary>A named event (Name).</summary>
	Named,
	/// <summary>A state value was set (Name, Value), as <c>setGuiParm</c> does.</summary>
	State,
	/// <summary>It gained (On) or lost focus: what the host decides from <see cref="Focus"/>.</summary>
	Activate,
	/// <summary>Another <c>.gui</c> file (Name) took its place, as RoE's <c>setGui</c> does.</summary>
	File,
}

/// <summary>
/// A component that takes GUI commands the game leaves to entities (an entity's HandleSingleGuiCommand), such as an
/// elevator's <c>changefloor</c>. On the host.
/// </summary>
public interface IDoom3GuiCommands
{
	/// <summary>Carry out a command (its words, the name first) given by a player's GUI, or return false to leave it to others.</summary>
	bool OnGuiCommand( IReadOnlyList<string> words, GameObject player );
}

/// <summary>
/// A Doom 3 GUI on a surface, drawn by the <see cref="Sandbox.WorldPanel"/> on the same object: a panel for each of its
/// windows, run by its own time. The object is placed so that the panel covers the GUI's 640 by 480 (see
/// <c>MapBuilder.AddGuis</c>). Only its file and the state the entity gives it are saved; the rest is made when it's
/// enabled. Like the game, it only runs while it could be seen: nearer than <see cref="DrawDistance"/> and in front.
/// </summary>
/// <remarks>
/// Players use it as in Doom 3 (<see cref="Doom3GuiFocus"/>): looking at it from near enough focuses it and puts the
/// cursor where they look, and use clicks (Sandbox's way; attack stays the weapon's). In multiplayer there's one GUI for
/// everyone: whatever happens to it goes to the host, which runs it, carries out the commands its scripts give (scripts
/// run on the host only) and sends it on to every client, whose copy runs it too, so they stay the same. The host also
/// keeps what happened to it (the last value of each state name, and the other events in order, up to
/// <see cref="HistoryLimit"/>), which a client that joins later replays on its copy, states first. That's an
/// approximation: a GUI's time only runs while a machine draws it, so copies were never exactly in step, and what was
/// dropped from a long history is lost.
/// </remarks>
[Title( "Doom 3 GUI" ), Category( "Doom 3" ), Icon( "tv" )]
public sealed class Doom3Gui : Component, Component.ExecuteInEditor, IDoom3Saved
{
	/// <summary>The size of a GUI's own coordinates, which cover the surface.</summary>
	public const float Width = 640, Height = 480;

	/// <summary>The root panels of world panels have a scale of 2, so a panel of 640 by 480 covers twice that.</summary>
	public static readonly Vector2 PanelSize = new( Width * 2, Height * 2 );

	/// <summary>How big the cursor is drawn in the GUI's coordinates (DrawCursor 0x53eb30: 64, or 32 for menus).</summary>
	const float CursorSize = 64;

	/// <summary>How big the cursor images are, in pixels (<c>ui/assets/guicursor_arrow.tga</c>, <c>guicursor_hand.tga</c>).</summary>
	const float CursorImageSize = 32;

	/// <summary>
	/// The pixel of a cursor image that points: the arrow's tip is its top left pixel, the hand's fingertip is at column 4
	/// of the top row (both images in pak000.pk4).
	/// </summary>
	static Vector2 CursorTip( int type ) => type == 1 ? new Vector2( 4, 0 ) : Vector2.Zero;

	[Property] public string Mount { get; set; } = "doom3";

	/// <summary>The <c>.gui</c> file.</summary>
	[Property] public string GuiPath { get; set; }

	/// <summary>The entity's keys that GUIs read: <c>gui_parm1</c> and on, and <c>gui_noninteractive</c>.</summary>
	[Property] public Dictionary<string, string> Parms { get; set; } = [];

	/// <summary>
	/// Which of its entity's GUIs it is: 1 for its <c>gui</c> key, 2 for <c>gui2</c>, 3 for <c>gui3</c>, which scripts number
	/// them by; 0 for one its material names, which isn't the entity's.
	/// </summary>
	[Property] public int Slot { get; set; } = 1;

	/// <summary>Whether players can use it at all (with its GUI's own rules on top).</summary>
	[Property] public bool Interactive { get; set; } = true;

	/// <summary>How far away it still runs and is drawn.</summary>
	[Property] public float DrawDistance { get; set; } = 2048;

	/// <summary>
	/// How many pixels across it has to be on screen to run and be drawn. Nothing can be made out in less, and the UI
	/// costs as much for a GUI a few pixels wide as for one that fills the screen.
	/// </summary>
	[Property] public float MinScreenSize { get; set; } = 16;

	/// <summary>
	/// Whether the sound inside its videos is played, from the middle of the GUI (where the object is). Doom 3 never plays
	/// it (Doom3.exe skips RoQ sound chunks), and only id's and Nerve's logos have any; the game plays videos' sound from
	/// sound shaders.
	/// </summary>
	[Property] public bool PlayVideoSound { get; set; } = true;

	/// <summary>How loud the sound of its videos is.</summary>
	[Property, Range( 0, 1 )] public float VideoVolume { get; set; } = 1;

	/// <summary>The running GUI, once it's been made.</summary>
	public GuiInstance Gui { get; private set; }

	/// <summary>The map entity whose GUI it is, if any.</summary>
	public Doom3Entity Entity { get; private set; }

	/// <summary>Whether the local player has it focused, so the cursor is drawn.</summary>
	public bool LocallyFocused { get; internal set; }

	/// <summary>
	/// Where the local player last looked at it, in the GUI's 640 by 480, set by <see cref="Doom3GuiFocus"/> and never sent:
	/// which cursor is drawn comes from it, so it's each player's own.
	/// </summary>
	public Vector2 LocalCursor { get; internal set; }

	Panel root;
	GuiPanel desktop;
	Panel cursor;
	int cursorType = -1;
	bool failed;
	RealTimeSince hiddenSince;
	bool isShown;
	bool changed;
	readonly GuiTextAtlas atlas = new();
	readonly List<GuiPanel> withText = [];
	readonly List<GuiVideo> videos = [];
	readonly GuiVideoSounds sounds = new();

	/// <summary>The connections that have it focused, on the host: it's active while any has.</summary>
	readonly HashSet<Guid> focusedBy = [];

	internal IdTech4Mount GameMount => Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount;

	/// <summary>
	/// What it's known by on every machine: its map entity's number and its object's name. Every machine builds the map
	/// itself, so object ids differ; only a GUI that isn't a numbered entity's goes by its object's id.
	/// </summary>
	public string Key => key ??= Entity.IsValid() && Entity.Number >= 0 ? $"{Entity.Number}/{GameObject.Name}" : GameObject.Id.ToString();

	string key;

	protected override void OnEnabled()
	{
		Entity = GameObject.Parent?.Components.GetInAncestorsOrSelf<Doom3Entity>();
		key = null;
		Entity?.AddGui( this );
		if ( !Scene.IsEditor )
			Doom3GuiFocus.Get( Scene )?.Register( this );
	}

	protected override void OnDisabled()
	{
		Entity?.RemoveGui( this );
		if ( !Scene.IsEditor )
			Doom3GuiFocus.Get( Scene )?.Unregister( this );
		sounds.Stop();
		atlas.Dispose();
		SetDrawn( true );
		isShown = false;
		root?.Delete( true );
		root = null;
		desktop = null;
		cursor = null;
		cursorType = -1;
		Gui = null;
		failed = false;
		LocallyFocused = false;
		focusedBy.Clear();
	}

	/// <summary>The GUI's time: the scene's while playing, so that GUIs of the same file stay in step as in the game.</summary>
	static float Now => (Game.IsPlaying ? Time.Now : RealTime.Now) * 1000;

	// Profiler scopes, under the engine's own IdTech4.Doom3Gui.Update for each GUI.
	static readonly ProfileScope ScopeBuild = new( "Doom3Gui.Build" );
	static readonly ProfileScope ScopeTick = new( "Doom3Gui.Tick" );
	static readonly ProfileScope ScopeSync = new( "Doom3Gui.Sync" );
	static readonly ProfileScope ScopeAtlas = new( "GuiTextAtlas.Update" );
	static readonly ProfileScope ScopeSounds = new( "Doom3Gui.VideoSounds" );
	static readonly ProfileScope ScopeCursor = new( "Doom3Gui.Cursor" );

	protected override void OnUpdate()
	{
		RunFocused();
		if ( failed || !Build() )
			return;

		bool shown = IsShown();
		root.Style.Display = shown ? DisplayMode.Flex : DisplayMode.None;
		SetDrawn( shown );
		if ( !shown )
		{
			// Its videos stop with it, as they're only played while drawn.
			sounds.Stop();
			isShown = false;
			// Its text's texture is only kept for a while after it's out of sight.
			if ( hiddenSince > 5 && atlas.Texture is not null )
				atlas.Dispose();
			return;
		}
		hiddenSince = 0;
		bool wasShown = isShown;
		isShown = true;
		// Nothing changes between its ticks but the time materials are drawn at, and what players do to it.
		bool ticked;
		using ( ScopeTick.Start() )
			ticked = Gui.Tick( Now );
		if ( ticked || !wasShown || changed )
		{
			changed = false;
			withText.Clear();
			videos.Clear();
			using ( ScopeSync.Start() )
				desktop.Sync( Vector2.Zero, new Rect( 0, 0, Width, Height ), withText, videos );
			using ( ScopeAtlas.Start() )
				atlas.Update( withText );
		}
		UpdateCursor();
		using ( ScopeSounds.Start() )
		{
			if ( PlayVideoSound )
				sounds.Update( videos, WorldPosition, VideoVolume );
			else
				sounds.Stop();
		}
	}

	/// <summary>
	/// On the host, each frame while a player has it focused, in the host's view or not: the event the game sends then, which
	/// has a timeline's commands carried out when they're due (see <see cref="GuiInstance.Run"/>). Other machines' copies
	/// run their timelines as they're drawn, and their commands go nowhere.
	/// </summary>
	void RunFocused()
	{
		if ( focusedBy.Count == 0 || !EnsureGui() )
			return;
		float before = Gui.Time;
		var commands = Gui.Run( Now );
		changed |= Gui.Time != before;
		if ( !string.IsNullOrWhiteSpace( commands ) )
			RunCommands( commands, focusedBy.First() );
	}

	/// <summary>
	/// Puts its world panel in or out of the cameras' game layer (its own render options): a hidden panel would still be
	/// drawn as an empty object in the translucent pass, where each world panel ends the batch it's in.
	/// </summary>
	void SetDrawn( bool on )
	{
		if ( Components.Get<Sandbox.WorldPanel>() is { } panel && panel.RenderOptions.Game != on )
			panel.RenderOptions.Game = on;
	}

	/// <summary>Whether a player could focus it now: from the game (0x100715a0), only through its entity's first GUI being interactive.</summary>
	public bool CanFocus
	{
		get
		{
			if ( !Interactive || Slot == 0 || !EnsureGui() )
				return false;
			var first = Slot == 1 || !Entity.IsValid() ? this : Entity.Guis.FirstOrDefault( x => x.Slot == 1 );
			return first is not null && first.EnsureGui() && first.Gui.IsInteractive;
		}
	}

	/// <summary>The cursor, drawn last (after the windows, as the desktop's Redraw does) while the local player has it focused.</summary>
	void UpdateCursor()
	{
		bool show = LocallyFocused && Gui.ShowsCursor;
		if ( !show )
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
			root.AddChild( cursor );
		}
		// Decided every frame, as the game moves the cursor (and so picks the cursor) every frame the GUI is focused: a click
		// or a timeline can show or hide a button while the view rests.
		int type;
		using ( ScopeCursor.Start() )
			type = Gui.HandAt( LocalCursor.x, LocalCursor.y ) ? 1 : 0;
		if ( type != cursorType && GameMount?.Guis is { } resources )
		{
			cursorType = type;
			// The images the game loads for its cursors (0x521711, 0x521735).
			var image = type == 1 ? "ui/assets/guicursor_hand" : "ui/assets/guicursor_arrow";
			cursor.Style.BackgroundImage = resources.Material( image )?.Layers.FirstOrDefault()?.Texture;
		}
		// Drawn where the local player aims, not at the shared cursor (the last event anyone sent), so each player sees their
		// own; kept on the GUI as the game keeps its cursor. DrawCursor (0x522480) puts the image's corner at the cursor;
		// here the image's tip is put there instead, on purpose: the game hides its crosshair while a GUI is focused, but
		// Sandbox's stays, and the hand's fingertip is CursorTip pixels in from the corner, which put it right of the aim.
		var tip = CursorTip( type ) * (CursorSize / CursorImageSize);
		cursor.Style.Display = DisplayMode.Flex;
		cursor.Style.Left = Length.Pixels( Math.Clamp( LocalCursor.x, 0, Width ) - tip.x );
		cursor.Style.Top = Length.Pixels( Math.Clamp( LocalCursor.y, 0, Height ) - tip.y );
	}

	/// <summary>
	/// Script commands the GUI leaves to the game: <c>resetCinematics</c> (0x540ec0: the videos of the window's background
	/// start again from when they're next drawn), <c>localSound</c> (0x533250: a sound played straight to the player, not
	/// from anywhere, which only the player whose doing it was hears) and <c>endGame</c> (0x532e90), the end of the credits.
	/// Every machine's copy gets to its <c>endGame</c> in its own time, so only the host's counts.
	/// </summary>
	void OnGuiCommand( GuiWindow window, GuiCommand.Other command )
	{
		if ( GameMount is not { } mount )
			return;
		if ( command.Name == "resetcinematics" )
		{
			if ( mount.Guis?.Material( window.Background.ReadText( window.Gui ) ) is { } material )
				foreach ( var video in material.Videos )
					video.Reset();
		}
		else if ( command.Name == "localsound" && hearsLocalSounds && !Application.IsDedicatedServer
			&& command.Arguments.FirstOrDefault() is { } shader && mount.FindSound( shader ) is { } sound )
			Doom3Pda.PlayLocal( sound );
		else if ( command.Name == "endgame" )
			Doom3LevelChange.Get( Scene )?.EndGame( GuiPath );
	}

	/// <summary>Whether the event being run is the local player's doing, so its local sounds are heard here.</summary>
	bool hearsLocalSounds;

	/// <summary>Makes the running GUI if it isn't there yet, so that it can take events before it's ever drawn.</summary>
	bool EnsureGui()
	{
		if ( Gui is not null )
			return true;
		if ( failed || GameMount is not { IsMounted: true, Guis: { } resources } )
			return false;
		if ( resources.Load( GuiPath ) is not { } decl )
		{
			failed = true;
			return false;
		}
		Gui = Make( decl, resources );
		return true;
	}

	GuiInstance Make( GuiDecl decl, GuiResources resources ) =>
		new( decl, GuiState.FromEntity( Parms ?? [] ) ) { OnCommand = OnGuiCommand, Fonts = resources.Font };

	// ---- Saves

	string IDoom3Saved.StateName => $"gui {GameObject.Name}";

	/// <summary>
	/// Its file if a script gave it another, the running GUI's state, windows and timelines, and what the host keeps for
	/// clients that join. It runs on the scene's time, so a timeline goes by how long it has run. Whether a player has it
	/// focused isn't kept, so one who looks at it after a load focuses it anew (its onActivate runs).
	/// </summary>
	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		var file = state.Text( "file", replacedPath );
		var screen = state.Part( "screen", () => Gui?.WriteState( Now, IsGiven ) );
		var values = state.List( "values", stateOrder.Count > 0 ? stateOrder.Select( x => (Name: x, Value: stateValues[x]) ) : null,
			x => new JsonArray( x.Name, x.Value ), x => (Name: (string)x[0], Value: (string)x[1]) );
		var events = state.List( "events", history.Count > 0 ? history : null,
			x => new JsonArray( (int)x.Kind, x.X, x.Y, x.On, x.Name ), x => new Recorded( (Doom3GuiEvent)(int)x[0], (float)x[1], (float)x[2], (bool)x[3], (string)x[4] ) );
		if ( file is null && screen is null && values is null && events is null )
			return;
		// The entity's, which scripts may have set since (see SetState). Before the GUI is made, which starts with them: a
		// state that's still what the entity gives isn't in the save (see IsGiven).
		if ( state.IsReading && Entity.IsValid() )
			foreach ( var (key, value) in Entity.Keys )
				if ( key.StartsWith( "gui_", StringComparison.OrdinalIgnoreCase ) )
					(Parms ??= [])[key.ToLowerInvariant()] = value;
		GuiInstance made = null;
		if ( screen is not null )
		{
			if ( GameMount?.Guis is not { } resources || resources.Load( file ?? GuiPath ) is not { } decl )
				throw new InvalidOperationException( $"there's no GUI {file ?? GuiPath}" );
			made = Make( decl, resources );
			made.LoadState( screen, Now );
		}
		if ( !state.IsReading )
			return;
		Replace( file ?? GuiPath );
		Gui = made;
		replacedPath = file;
		stateOrder.Clear();
		stateValues.Clear();
		foreach ( var (name, value) in values ?? [] )
		{
			stateOrder.Add( name );
			stateValues[name] = value;
		}
		history.Clear();
		history.AddRange( events ?? [] );
	}

	/// <summary>Whether a state value is what the entity's keys give a new GUI, now and after a load.</summary>
	bool IsGiven( string name, string value ) =>
		name.StartsWith( "gui_parm", StringComparison.OrdinalIgnoreCase ) && Parms?.GetValueOrDefault( name.ToLowerInvariant() ) == value
			&& (!Entity.IsValid() || Entity.Keys.GetValueOrDefault( name ) == value);

	/// <summary>
	/// Puts another <c>.gui</c> file in its place (RoE's setGui): the running GUI and its panels go, and the new one is made
	/// from the entity's GUI keys as a map's GUI is, as the game gives a GUI it sets its entity's gui_parm keys and
	/// gui_noninteractive (d3xp gamex86.dll 0x100205a0).
	/// </summary>
	void Replace( string path )
	{
		GuiPath = GameFiles.Normalize( path );
		sounds.Stop();
		root?.Delete( true );
		root = null;
		desktop = null;
		cursor = null;
		cursorType = -1;
		Gui = null;
		failed = false;
		changed = true;
	}

	/// <summary>Makes the GUI and its panels once the mount and the world panel are ready. Gives whether they are.</summary>
	bool Build()
	{
		if ( root.IsValid() )
			return true;
		using var profile = ScopeBuild.Start();
		if ( Components.Get<Sandbox.WorldPanel>()?.GetPanel() is not { } parent || !EnsureGui() || GameMount?.Guis is not { } resources )
			return false;

		root = new Panel();
		root.Style.Position = PositionMode.Absolute;
		root.Style.Left = 0;
		root.Style.Top = 0;
		root.Style.Width = Length.Pixels( Width );
		root.Style.Height = Length.Pixels( Height );
		root.Style.OverflowX = root.Style.OverflowY = OverflowMode.Clip;
		root.Style.PointerEvents = PointerEvents.None;
		// Known difference: the UI blends in linear space and Doom 3 in gamma space, so dark overlays let more through
		// here (edges and dark bands of screens are lighter than in dhewm3). "isolation: isolate" blends in gamma
		// space, but its layer came out a gamma step too dark, so it isn't used.
		parent.AddChild( root );
		desktop = GuiPanel.Create( Gui.Desktop, resources );
		root.AddChild( desktop );
		cursor = null;
		cursorType = -1;
		return true;
	}

	/// <summary>Whether it could be seen: in front of it and near enough. Always while editing, where the camera isn't the scene's.</summary>
	bool IsShown()
	{
		if ( !Game.IsPlaying || Scene.Camera is not { } camera )
			return true;
		var toCamera = camera.WorldPosition - WorldPosition;
		float distance = toCamera.Length;
		if ( distance > DrawDistance || Vector3.Dot( toCamera, WorldRotation.Forward ) <= 0 )
			return false;

		// In view: within a cone that holds the screen's corners whichever way the field of view is measured (twice
		// its tangent covers wide screens), widened by how big it is.
		var scale = WorldScale;
		float radius = 0.5f * new Vector2( scale.y * PanelSize.x, scale.z * PanelSize.y ).Length * Sandbox.UI.WorldPanel.ScreenToWorldScale;
		if ( distance <= radius )
			return true;
		float tangent = MathF.Tan( MathF.Min( camera.FieldOfView, 170 ).DegreeToRadian() * 0.5f );
		float halfAngle = MathF.Atan( 2 * tangent ) + MathF.Asin( radius / distance );
		if ( Vector3.Dot( -toCamera / distance, camera.WorldRotation.Forward ) < MathF.Cos( MathF.Min( halfAngle, MathF.PI ) ) )
			return false;

		// Big enough on screen to make anything out (taking the field of view as horizontal, which errs towards bigger).
		float pixels = 2 * radius / distance * (Screen.Width * 0.5f) / tangent;
		if ( pixels < MinScreenSize )
			return false;

		// In an area the camera can see through the map's portals, as the game only draws surfaces of areas its view
		// reaches (see Doom3Areas).
		return Doom3Areas.Get( Scene ) is not { HasMap: true } areas || areas.CanSee( camera, AreasOf( areas ) );
	}

	/// <summary>The map areas its surface is in, worked out again when it moves; null if they can't be told (always seen).</summary>
	int[] areas;
	Transform areasAt;
	bool hasAreas;

	/// <summary>
	/// The areas of its middle and of points near its corners, 1 unit in front of it (where it's seen from): a GUI on a wall
	/// is on the edge of its area, one on a door is in the door's portal, and a big one can reach into another area.
	/// </summary>
	int[] AreasOf( Doom3Areas map )
	{
		var transform = WorldTransform;
		if ( hasAreas && transform == areasAt )
			return areas;
		var scale = WorldScale;
		float across = 0.4f * PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale * scale.y;
		float down = 0.4f * PanelSize.y * Sandbox.UI.WorldPanel.ScreenToWorldScale * scale.z;
		var rotation = WorldRotation;
		var front = WorldPosition + rotation.Forward;
		var left = rotation.Left * across;
		var up = rotation.Up * down;
		Span<Vector3> points = [front, front + left + up, front - left + up, front + left - up, front - left - up];
		areas = map.AreasOf( points );
		areasAt = transform;
		hasAreas = true;
		return areas;
	}

	/// <summary>
	/// Where a ray from <paramref name="eye"/> meets the GUI, within <paramref name="range"/>, from the side it's read
	/// from: the distance and the point in the GUI's 640 by 480. The game traces the GUI's surface (GuiTrace, Doom3.exe
	/// 0x4b35c0); this takes the surface to be the GUI's rect.
	/// </summary>
	public bool Trace( Vector3 eye, Vector3 direction, float range, out float distance, out Vector2 point )
	{
		distance = 0;
		point = default;
		var normal = WorldRotation.Forward;
		float facing = Vector3.Dot( direction, normal );
		if ( facing >= 0 )
			return false;
		distance = Vector3.Dot( WorldPosition - eye, normal ) / facing;
		if ( distance < 0 || distance > range )
			return false;
		// From GuiPlacement: across is the object's left (local y), down its -z, and the panel spans PanelSize pixels.
		var local = WorldTransform.PointToLocal( eye + direction * distance );
		float across = PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale, down = PanelSize.y * Sandbox.UI.WorldPanel.ScreenToWorldScale;
		float u = local.y / across + 0.5f, v = 0.5f - local.z / down;
		if ( u < 0 || u > 1 || v < 0 || v > 1 )
			return false;
		point = new Vector2( u * Width, v * Height );
		return true;
	}

	// ---- Events: everything that changes the GUI goes through the host, then to everyone.

	static bool IsHostHere => !Networking.IsActive || Networking.IsHost;

	static Guid LocalConnection => Connection.Local?.Id ?? Guid.Empty;

	/// <summary>Something the local player did to it: run on the host, then on everyone's copy.</summary>
	internal void Send( Doom3GuiEvent kind, float x = 0, float y = 0, bool on = false, string name = "", string value = "" )
	{
		if ( IsHostHere )
			OnHost( kind, x, y, on, name ?? "", value ?? "", LocalConnection );
		else
			HostReceive( Key, (int)kind, x, y, on, name ?? "", value ?? "" );
	}

	// The event goes over the network as an int: a mount's own enum isn't in the TypeLibrary unless it's exposed, and
	// RPCs then throw "Unhandled type" (play mode in Sandbox is always networked, so even alone).
	[Rpc.Host]
	static void HostReceive( string key, int kind, float x, float y, bool on, string name, string value )
	{
		var connection = Rpc.Caller;
		var caller = connection?.Id ?? Guid.Empty;
		if ( Game.ActiveScene is not { } scene || Doom3GuiFocus.Get( scene )?.Find( key ) is not { } gui )
			return;
		// A cursor that isn't a number would stay in the shared GUI's cursor for the session (MoveMouse keeps NaN); one far
		// outside it (1e30, which the move to the corner, −2000, doesn't bring back) is clamped below.
		if ( connection is { IsHost: false } && (!float.IsFinite( x ) || !float.IsFinite( y ) || !gui.TakesFromClient( (Doom3GuiEvent)kind, on, caller )) )
		{
			if ( refusedFrom.Add( $"{caller}/{kind}" ) )
				Log.Warning( $"Doom 3: refused GUI event {(Doom3GuiEvent)kind} on {key} from {connection.DisplayName}: not something its player could do to that GUI (reported once per kind)" );
			return;
		}
		if ( connection is { IsHost: false } )
		{
			// A client's cursor is where its view meets the GUI's rect (Doom3GuiFocus), so within it.
			x = Math.Clamp( x, 0, Width );
			y = Math.Clamp( y, 0, Height );
		}
		gui.OnHost( (Doom3GuiEvent)kind, x, y, on, name, value, caller );
	}

	static readonly HashSet<string> refusedFrom = [];

	/// <summary>
	/// How much further than <see cref="Doom3GuiFocus.Range"/> a client's player may be from a GUI it sends events to, as the
	/// host sees it: room for the player having moved while its event was on the way.
	/// </summary>
	const float ClientReachSlack = 64;

	/// <summary>
	/// On the host: whether an event from a client is one its player could send to this GUI. A client sends only what
	/// <see cref="Doom3GuiFocus"/> sends: the cursor, its focus on and off, and the use button (the PDA's screen is its
	/// own and sends nothing). Everything else (state values, a new file, triggers, named events, activation) comes from the
	/// host's own game, so it's refused from a client, which the host would otherwise have run, sent to everyone and kept
	/// for later joiners. The cursor, focus on and the button only from a player within the GUI's reach, the button only
	/// while that player has it focused; focus off always (it only takes a focus away).
	/// </summary>
	bool TakesFromClient( Doom3GuiEvent kind, bool on, Guid caller )
	{
		switch ( kind )
		{
			case Doom3GuiEvent.Focus when !on:
				return true;
			case Doom3GuiEvent.Focus:
			case Doom3GuiEvent.Cursor:
				return InReachOf( caller );
			case Doom3GuiEvent.Button:
				return focusedBy.Contains( caller ) && InReachOf( caller );
			default:
				return false;
		}
	}

	/// <summary>Whether a connection's player has arrived in the map, and its eye is near enough the GUI's rect to use it (see <see cref="ClientReachSlack"/>).</summary>
	bool InReachOf( Guid connection )
	{
		PlayerController player = null;
		foreach ( var candidate in Scene.GetAllComponents<PlayerController>() )
		{
			if ( candidate.Network.Owner?.Id == connection )
			{
				player = candidate;
				break;
			}
		}
		if ( player is null || Doom3LevelChange.IsComing( player ) )
			return false;
		var local = WorldTransform.PointToLocal( player.EyeTransform.Position );
		float across = PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale * 0.5f, down = PanelSize.y * Sandbox.UI.WorldPanel.ScreenToWorldScale * 0.5f;
		var nearest = new Vector3( 0, Math.Clamp( local.y, -across, across ), Math.Clamp( local.z, -down, down ) );
		return local.Distance( nearest ) * WorldScale.x <= Doom3GuiFocus.Range + ClientReachSlack;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void ClientsApply( string key, int kind, float x, float y, bool on, string name, string value, Guid by )
	{
		if ( Networking.IsHost || Game.ActiveScene is not { } scene )
			return;
		// What happened before the host's state arrives is in its history, so it would run twice.
		if ( Doom3EntitySync.Get( scene ) is { AwaitingState: true } )
			return;
		if ( Doom3GuiFocus.Get( scene )?.Find( key ) is { } gui )
			gui.Apply( (Doom3GuiEvent)kind, x, y, on, name, value, by );
	}

	/// <summary>
	/// On the host: a connection left (see <see cref="Doom3GuiFocus"/>). If it had this focused, its focus goes as when its
	/// view leaves (<see cref="OnHost"/> with focus off): the last one out deactivates it. What the game does with a leaving
	/// player's focused GUI wasn't checked; this is the mount's shared-GUI rule (active while anyone looks at it).
	/// </summary>
	internal void ConnectionLeft( Guid connection )
	{
		if ( focusedBy.Contains( connection ) )
			OnHost( Doom3GuiEvent.Focus, 0, 0, false, "", "", connection );
	}

	/// <summary>
	/// On the host: focus counts are kept here (it's active while anyone looks at it), the event runs on the host's GUI,
	/// the commands its scripts give are carried out, and it goes on to the clients.
	/// </summary>
	void OnHost( Doom3GuiEvent kind, float x, float y, bool on, string name, string value, Guid by )
	{
		// A button comes with where its player's cursor is (see Doom3GuiFocus): the shared cursor goes there first, on the
		// host and on everyone's copy, so the click lands where that player points and the history keeps that place.
		if ( kind == Doom3GuiEvent.Button )
			OnHost( Doom3GuiEvent.Cursor, x, y, false, "", "", by );
		if ( kind == Doom3GuiEvent.Focus )
		{
			if ( on )
				GiveFocusState( by );
			bool wasActive = focusedBy.Count > 0;
			if ( on )
				focusedBy.Add( by );
			else
				focusedBy.Remove( by );
			bool active = focusedBy.Count > 0;
			if ( active == wasActive )
				return;
			kind = Doom3GuiEvent.Activate;
			on = active;
		}
		Remember( kind, on, name, value );
		var commands = Apply( kind, x, y, on, name, value, by );
		if ( !string.IsNullOrWhiteSpace( commands ) )
			RunCommands( commands, by );
		if ( !Networking.IsActive )
			return;
		if ( kind == Doom3GuiEvent.State && by == Guid.Empty )
		{
			// A script's state value waits for the end of the fixed update, the latest of each name (see SendStates).
			if ( !statesToSend.ContainsKey( name ?? "" ) )
				stateSendOrder.Add( name ?? "" );
			statesToSend[name ?? ""] = value;
			Doom3GuiFocus.Get( Scene )?.StatesWaiting( this );
			return;
		}
		// What waits goes first, so clients run this GUI's events in the host's order.
		SendStates();
		ClientsApply( Key, (int)kind, x, y, on, name, value, by );
	}

	/// <summary>
	/// On the host: script state values waiting to go to clients, by name, and the order they were first set in. Map scripts
	/// set a GUI parm to a new value every frame in loops; sending each to every client as a message of its own made 3,000
	/// messages a second at the host's frame rate in a test, where one a fixed update, the host's message rate, carries the
	/// same.
	/// </summary>
	readonly Dictionary<string, string> statesToSend = new( StringComparer.Ordinal );
	readonly List<string> stateSendOrder = [];

	/// <summary>Sends this GUI's waiting state values (see <see cref="statesToSend"/>), each name's latest.</summary>
	internal void SendStates()
	{
		if ( stateSendOrder.Count == 0 )
			return;
		if ( Networking.IsActive )
			foreach ( var name in stateSendOrder )
				ClientsApply( Key, (int)Doom3GuiEvent.State, 0, 0, false, name, statesToSend[name], Guid.Empty );
		stateSendOrder.Clear();
		statesToSend.Clear();
	}

	// ---- History, on the host, for clients that join later.

	/// <summary>The most events (other than state values) kept for clients that join later; the oldest go first.</summary>
	public const int HistoryLimit = 256;

	/// <summary>An event kept for clients that join later.</summary>
	struct Recorded
	{
		public Doom3GuiEvent Kind;
		public float X, Y;
		public bool On;
		public string Name;

		public Recorded( Doom3GuiEvent kind, float x, float y, bool on, string name )
		{
			Kind = kind;
			X = x;
			Y = y;
			On = on;
			Name = name;
		}
	}

	/// <summary>The last value of each state name, by when it was first set.</summary>
	readonly List<string> stateOrder = [];
	readonly Dictionary<string, string> stateValues = [];
	readonly List<Recorded> history = [];

	/// <summary>The file a script put in its place (setGui), which a client that joins gets before its states; null if none did.</summary>
	string replacedPath;

	/// <summary>
	/// Keeps an event that the host runs. Cursor moves aren't kept: a button keeps where the cursor was when it went down
	/// or up, which is all a click needs.
	/// </summary>
	void Remember( Doom3GuiEvent kind, bool on, string name, string value )
	{
		switch ( kind )
		{
			case Doom3GuiEvent.Cursor:
			case Doom3GuiEvent.Focus:
				return;
			// A new GUI: nothing of the old one's matters to a client that joins later, which gets the file before the rest.
			case Doom3GuiEvent.File:
				stateOrder.Clear();
				stateValues.Clear();
				history.Clear();
				replacedPath = name;
				return;
			case Doom3GuiEvent.State:
				if ( !stateValues.ContainsKey( name ) )
					stateOrder.Add( name );
				stateValues[name] = value;
				return;
		}
		float x = 0, y = 0;
		if ( kind == Doom3GuiEvent.Button && EnsureGui() )
			(x, y) = (Gui.CursorX, Gui.CursorY);
		if ( history.Count >= HistoryLimit )
			history.RemoveAt( 0 );
		history.Add( new Recorded( kind, x, y, on, name ) );
	}

	/// <summary>Whether the host has anything of it to give a client that joins.</summary>
	internal bool HasHistory => replacedPath is not null || stateOrder.Count > 0 || history.Count > 0;

	/// <summary>
	/// Writes what the host kept: its key, the file a script put in its place ("" if none), the number of state values and
	/// each name and value, then the number of other events and each one's kind (a byte), cursor x and y (floats), on (a
	/// byte) and name.
	/// </summary>
	internal void WriteHistory( ref ByteStream stream )
	{
		stream.Write( Key );
		stream.Write( replacedPath ?? "" );
		stream.Write( stateOrder.Count );
		foreach ( var name in stateOrder )
		{
			stream.Write( name );
			stream.Write( stateValues[name] ?? "" );
		}
		stream.Write( history.Count );
		foreach ( var recorded in history )
		{
			stream.Write( (byte)recorded.Kind );
			stream.Write( recorded.X );
			stream.Write( recorded.Y );
			stream.Write( (byte)(recorded.On ? 1 : 0) );
			stream.Write( recorded.Name ?? "" );
		}
	}

	/// <summary>Reads what <see cref="WriteHistory"/> wrote and replays it on this machine's copy, if it has the GUI.</summary>
	internal static void ReadHistory( ref ByteStream stream, Doom3GuiFocus focus )
	{
		var key = stream.Read<string>();
		var gui = focus?.Find( key );
		var file = stream.Read<string>() ?? "";
		if ( file.Length > 0 )
			gui?.Apply( Doom3GuiEvent.File, 0, 0, false, file, "", Guid.Empty );
		int states = stream.Read<int>();
		for ( int i = 0; i < states; i++ )
		{
			var name = stream.Read<string>() ?? "";
			var value = stream.Read<string>() ?? "";
			gui?.Apply( Doom3GuiEvent.State, 0, 0, false, name, value, Guid.Empty );
		}
		int events = stream.Read<int>();
		for ( int i = 0; i < events; i++ )
		{
			var kind = (Doom3GuiEvent)stream.Read<byte>();
			float x = stream.Read<float>(), y = stream.Read<float>();
			bool on = stream.Read<byte>() != 0;
			var name = stream.Read<string>() ?? "";
			if ( gui is null )
				continue;
			if ( kind == Doom3GuiEvent.Button )
				gui.Apply( Doom3GuiEvent.Cursor, x, y, false, "", "", Guid.Empty );
			gui.Apply( kind, x, y, on, name, "", Guid.Empty, replayed: true );
		}
	}

	/// <summary>
	/// From idPlayer::UpdateFocus (0x10071bfe on): when a player focuses an entity's GUI, its state gets the player's
	/// inventory count, health, stamina and armor, and the entity's <c>gui_parm</c> keys again. Health is "%i" of the health
	/// (0x10071dc0..); armor is "%i%%" of the armor itself, not of a maximum (0x10071e2d..): Sandbox's player's
	/// <see cref="Component.IDamageable.Armour"/>, which is Doom 3's armor here. Stamina is "%i%%" of stamina / pm_stamina
	/// × 100, which the mount hasn't got, so it's full.
	/// </summary>
	void GiveFocusState( Guid by )
	{
		var vitals = PlayerOf( by )?.Components.GetInDescendantsOrSelf<Component.IDamageable>();
		bool known = vitals is { MaxHealth: > 0 };
		int health = known ? (int)vitals.Health : 100;
		int armor = known ? (int)vitals.Armour : 0;
		// Most of it is what the last look at it gave, which every machine has.
		void Give( string name, string value )
		{
			if ( !HasState( name, value ?? "" ) )
				OnHost( Doom3GuiEvent.State, 0, 0, false, name, value ?? "", by );
		}
		var store = Doom3Progression.Get( Scene );
		var items = store?.Items ?? [];
		Give( "inv_count", items.Count.ToString() );
		for ( int i = 0; i < items.Count; i++ )
		{
			var item = items[i];
			if ( !string.IsNullOrEmpty( item.Icon ) )
				Give( $"inv_icon_{i}", item.Icon );
			if ( !string.IsNullOrEmpty( item.Text ) )
				Give( $"inv_text_{i}", item.Text );
			if ( !string.IsNullOrEmpty( item.Id ) )
				Give( $"inv_id_{i}", item.Id );
			if ( string.IsNullOrEmpty( item.Name ) )
				continue;
			Give( $"inv_name_{i}", item.Name );
			// What the GUI of a door that requires it looks for (GuiState: gui::*gui_parm7).
			Give( item.Name, "1" );
		}
		foreach ( var name in store?.SecurityNames ?? [] )
			Give( name, "1" );
		if ( GameMount is ResurrectionOfEvilMount )
			Give( PowerCellCount, (store?.PowerCells ?? 0).ToString() );
		Give( "player_health", health.ToString( System.Globalization.CultureInfo.InvariantCulture ) );
		Give( "player_stamina", "100%" );
		Give( "player_armor", $"{armor.ToString( System.Globalization.CultureInfo.InvariantCulture )}%" );
		IEnumerable<KeyValuePair<string, string>> keys = Entity.IsValid() ? Entity.Keys : Parms;
		foreach ( var (key, value) in keys.ToArray() )
			if ( key.StartsWith( "gui_parm", StringComparison.OrdinalIgnoreCase ) )
				Give( key, value );
	}

	const string PowerCellCount = "powercell_count";

	/// <summary>
	/// On the host: power cells were found or used up, which Resurrection of Evil tells the GUI a player has focused
	/// (d3xp 0x1008f8be, 0x1008aaba).
	/// </summary>
	internal void PowerCellsChanged( int count )
	{
		if ( focusedBy.Count > 0 && GameMount is ResurrectionOfEvilMount )
			OnHost( Doom3GuiEvent.State, 0, 0, false, PowerCellCount, count.ToString(), Guid.Empty );
	}

	/// <summary>
	/// Runs an event on this machine's GUI. Gives the commands its scripts gave, which only the host carries out. One that's
	/// <paramref name="replayed"/> for a client that joined is long over: what an activation or a trigger starts begins when the
	/// GUI last ran rather than now, so it's at its end by the next event.
	/// </summary>
	string Apply( Doom3GuiEvent kind, float x, float y, bool on, string name, string value, Guid by, bool replayed = false )
	{
		if ( kind == Doom3GuiEvent.File )
		{
			Replace( name );
			return "";
		}
		if ( !EnsureGui() )
			return "";
		changed = true;
		hearsLocalSounds = by == LocalConnection;
		float time = replayed ? Gui.Time : Now;
		try
		{
			switch ( kind )
			{
				case Doom3GuiEvent.Cursor:
					return Gui.MoveCursorTo( Now, x, y );
				case Doom3GuiEvent.Button:
					return Gui.MouseButton( Now, on );
				case Doom3GuiEvent.Activate:
					return Gui.Activate( time, on );
				case Doom3GuiEvent.Trigger:
					Gui.Trigger( time );
					return "";
				case Doom3GuiEvent.Named:
					return Gui.NamedEvent( name );
				case Doom3GuiEvent.State:
					Gui.State.Set( name, value );
					return "";
			}
			return "";
		}
		finally
		{
			hearsLocalSounds = false;
		}
	}

	/// <summary>The player of a connection (the host's own for an empty one), as the activator of what the GUI does.</summary>
	GameObject PlayerOf( Guid connection )
	{
		PlayerController first = null;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			first ??= player;
			var owner = player.Network.Owner?.Id ?? Guid.Empty;
			if ( owner == connection || connection == LocalConnection && !player.IsProxy )
				return player.GameObject;
		}
		return first?.GameObject;
	}

	static readonly HashSet<string> reported = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Carries out the commands a GUI's scripts gave, as idEntity::HandleGuiCommands (gamex86.dll 0x10024910) does with the
	/// player as the one doing it: commands are split by ';'.
	/// </summary>
	void RunCommands( string text, Guid by )
	{
		var player = PlayerOf( by );
		var words = new List<string>();
		foreach ( var command in Split( text ) )
		{
			words.Clear();
			words.AddRange( command );
			if ( words.Count == 0 )
				continue;
			var name = words[0];
			switch ( name.ToLowerInvariant() )
			{
				// activate [entity]: the named entity is activated (no GUIs triggered), or the GUI's entity's targets are,
				// which triggers their GUIs.
				case "activate":
					if ( words.Count > 1 )
					{
						// SIG_TRIGGER, then the activation (0x10024ae6).
						if ( Doom3ScriptSystem.Get( Scene )?.Find( words[1], GameObject ) is { } named )
						{
							Doom3Signal.Raise( named, Doom3Signal.Trigger );
							named.Activate( player );
						}
					}
					else
						Entity?.ActivateTargets( player );
					break;
				// runScript function: a thread on the function, with no self.
				case "runscript":
					if ( words.Count > 1 )
						Doom3ScriptSystem.Get( Scene )?.RunScript( string.Concat( words.Skip( 1 ) ), $"{Key} gui runScript", GameObject );
					break;
				// play shader: StartSoundShader( shader, SND_CHANNEL_ANY ) on the GUI's entity (0x10024d62), through its emitter
				// like any other entity sound. A GUI that isn't an entity's plays it from where it is, for everyone.
				case "play":
					if ( words.Count > 1 )
					{
						if ( Entity is { Number: >= 0 } guiEntity )
							Doom3SoundEmitter.For( guiEntity )?.StartShader( words[1], 0 );
						else
							PlayEverywhere( Key, words[1] );
					}
					break;
				// setkeyval entity key value.
				case "setkeyval":
					if ( words.Count > 3 && Doom3ScriptSystem.Get( Scene )?.Find( words[1], GameObject ) is { } target )
						Doom3EntitySync.SetKey( target, words[2], words[3] );
					break;
				// setshaderparm index value (0x10024e27): the GUI's entity's parm, atoi and atof.
				case "setshaderparm":
					if ( words.Count > 2 && Entity is { } owner )
						Doom3ShaderParms.For( owner )?.SetParm( (int)Doom3EntityEvents.LeadingNumber( words[1], true ), Doom3EntityEvents.LeadingNumber( words[2], false ) );
					break;
				case "print":
					Log.Info( $"Doom 3 gui {Key}: {string.Join( ' ', words.Skip( 1 ) )}" );
					break;
				case "close":
					break;
				// From idPlayer's HandleSingleGuiCommand (0x1007c96d): a health station gives up to 10 of what gui_parm1 holds,
				// up to full health, and keeps the rest.
				case "addhealth":
					AddHealth( player );
					break;
				default:
					if ( EntitiesHandle( words, player ) )
						break;
					if ( reported.Add( name ) )
						Log.Info( $"Doom 3 gui {Key}: '{name}' isn't handled yet" );
					break;
			}
		}
	}

	/// <summary>
	/// A command the GUI doesn't know, offered as HandleGuiCommands (gamex86.dll 0x10024910, at 0x1002510f) offers it to
	/// HandleSingleGuiCommand: the player's (the mount's player commands are the cases above), then the GUI's entity's, then
	/// each of its targets', until one takes it.
	/// </summary>
	bool EntitiesHandle( List<string> words, GameObject player )
	{
		if ( Entity is not { } owner || !owner.IsValid() )
			return false;
		foreach ( var target in owner.TargetEntities().Prepend( owner ).ToArray() )
			foreach ( var handler in target.Components.GetAll<IDoom3GuiCommands>( FindMode.EverythingInSelf ) )
				if ( handler.OnGuiCommand( words, player ) )
					return true;
		return false;
	}

	/// <summary>Commands as words: split by ';' and white space, with quoted words kept whole.</summary>
	static IEnumerable<List<string>> Split( string text )
	{
		var words = new List<string>();
		int i = 0;
		while ( i < text.Length )
		{
			char c = text[i];
			if ( c == ';' )
			{
				yield return words;
				words = [];
				i++;
			}
			else if ( char.IsWhiteSpace( c ) )
			{
				i++;
			}
			else if ( c == '"' )
			{
				int end = text.IndexOf( '"', i + 1 );
				if ( end < 0 )
					end = text.Length;
				words.Add( text[(i + 1)..end] );
				i = end + 1;
			}
			else
			{
				int start = i;
				while ( i < text.Length && text[i] != ';' && !char.IsWhiteSpace( text[i] ) )
					i++;
				words.Add( text[start..i] );
			}
		}
		yield return words;
	}

	/// <summary>
	/// A health station's <c>addhealth</c> (idPlayer's GUI command handler, base gamex86.dll 0x1007c96d; the only station
	/// command in the shipped GUIs, there are no armor stations): with health under 100 (the game's constant; Sandbox's
	/// MaxHealth here, also 100), the entity's <c>gui_parm1</c> (atoi) is what's left; up to 10 of it is given, capped, and
	/// what's left goes back to the entity's key and the GUI's state. How often it's sent is the GUI script's business.
	/// </summary>
	void AddHealth( GameObject player )
	{
		if ( player?.Components.GetInDescendantsOrSelf<Component.IDamageable>() is not { } vitals || vitals.MaxHealth <= 0 || vitals.Health >= vitals.MaxHealth )
			return;
		var key = "gui_parm1";
		int stored = Formats.PlayerItems.Atoi( Entity?.Key( key ) ?? Parms.GetValueOrDefault( key ) ?? "0" );
		int given = Math.Min( 10, stored );
		SetState( key, (stored - given).ToString() );
		vitals.Health = MathF.Min( vitals.Health + given, vitals.MaxHealth );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void PlayEverywhere( string key, string shader )
	{
		if ( Application.IsDedicatedServer || Game.ActiveScene is not { } scene || Doom3GuiFocus.Get( scene )?.Find( key ) is not { } gui )
			return;
		if ( gui.GameMount?.FindSound( shader ) is { } sound )
			gui.GameObject.PlaySound( sound );
	}

	// ---- Script events (on the host): the entity's GUIs answer the GUI natives.

	/// <summary>
	/// A state value set from the game, on the host, for everyone. From setGuiParm (0x1001cb40): keys that start with
	/// <c>gui_</c> are also kept as the entity's keys, which are given to the GUI again each time a player focuses it.
	/// </summary>
	public void SetState( string key, string value )
	{
		if ( key.StartsWith( "gui_", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( Entity.IsValid() )
				Doom3EntitySync.SetKey( Entity, key, value );
			Parms[key.ToLowerInvariant()] = value;
		}
		// Map scripts set GUI parms every frame in loops, mostly to what they were (map_mc_underground.script's crane loop sets
		// gui_parm2 on three GUIs each frame): a value the GUI and the history already have changes nothing, so it isn't run
		// and sent to everyone again. Setting a state only stores it (GuiState.Set).
		if ( HasState( key, value ) )
			return;
		OnHost( Doom3GuiEvent.State, 0, 0, false, key, value, Guid.Empty );
	}

	/// <summary>On the host: whether a state value is what the GUI and the history have already.</summary>
	bool HasState( string key, string value ) =>
		stateValues.TryGetValue( key, out var last ) && last == value && (Gui is null || Gui.State.Get( key ) == (value ?? ""));

	/// <summary>Its entity was triggered (idEntity::ActivateTargets 0x1001f100, sys.trigger 0x101419b0): onTrigger runs, for everyone.</summary>
	public void Trigger()
	{
		if ( IsHostHere )
			OnHost( Doom3GuiEvent.Trigger, 0, 0, false, "", "", Guid.Empty );
	}

	/// <summary>Answers a GUI event for an entity, from its GUIs. Gives whether it was one.</summary>
	internal static bool EntityEvent( Doom3Entity entity, ref ScriptCall call )
	{
		var guis = entity.Guis;
		switch ( call.Name )
		{
			// setGuiParm (0x1001cb40) and setGuiFloat (0x1001cbc0, "%f"): every GUI of the entity.
			case "setGuiParm":
			case "setGuiFloat":
			{
				var key = call.String( 0 );
				var value = call.Name == "setGuiFloat" ? call.Float( 1 ).ToString( "F6", System.Globalization.CultureInfo.InvariantCulture ) : call.String( 1 );
				foreach ( var gui in guis.ToArray() )
					if ( gui.Slot is >= 1 and <= 3 )
						gui.SetState( key, value );
				return true;
			}
			// RoE's (d3xp gamex86.dll): numbered from 1.
			case "getGuiParm":
				call.Return( Numbered( guis, call.Float( 0 ) ) is { } read && read.EnsureGui() ? read.Gui.State.Get( call.String( 1 ) ) : "" );
				return true;
			case "getGuiParmFloat":
				call.Return( Numbered( guis, call.Float( 0 ) ) is { } number && number.EnsureGui() && Lexer.TryParse( number.Gui.State.Get( call.String( 1 ) ), out float f ) ? f : 0f );
				return true;
			case "guiNamedEvent":
				if ( Numbered( guis, call.Float( 0 ) ) is { } named )
					named.OnHost( Doom3GuiEvent.Named, 0, 0, false, call.String( 1 ), "", Guid.Empty );
				return true;
			// RoE's setGui (d3xp gamex86.dll 0x10022b30): a number from 1 to 3, else only a warning; the GUI is found by file
			// (uiManager FindGui, shared, not unique), given the entity's GUI keys and put in that slot of its render entity.
			// Here every surface of the entity that shows that slot gets it, through the host for everyone. A slot with no
			// surface shows nothing, in the game too (there's no GUI surface to draw it on).
			case "setGui":
			{
				int slot = (int)call.Float( 0 );
				if ( slot is < 1 or > 3 )
				{
					Log.Warning( $"Entity '{entity.EntityName}' doesn't have a GUI {slot}" );
					return true;
				}
				var path = call.String( 1 ) ?? "";
				foreach ( var gui in guis.ToArray() )
				{
					if ( gui.Slot != slot )
						continue;
					gui.OnHost( Doom3GuiEvent.File, 0, 0, false, path, "", Guid.Empty );
					// The entity's gui_parm keys as they are now (setGuiParm keeps gui_ keys as the entity's, which only the
					// host has), so that clients' new GUI and a joiner's get them too, as the game's does from its spawnArgs.
					foreach ( var (key, value) in gui.Parms.ToArray() )
						if ( key.StartsWith( "gui_parm", StringComparison.OrdinalIgnoreCase ) )
							gui.OnHost( Doom3GuiEvent.State, 0, 0, false, key, value ?? "", Guid.Empty );
				}
				return true;
			}
			// RoE's precacheGui (0x100202a0): FindGui with the GUI loaded and made unique, so that it's ready when it's set;
			// nothing on the entity changes. Here the file is read into the mount's cache.
			case "precacheGui":
				if ( entity.Game?.Guis is { } resources )
					resources.Load( GameFiles.Normalize( call.String( 0 ) ?? "" ) );
				return true;
		}
		return false;
	}

	static Doom3Gui Numbered( List<Doom3Gui> guis, float number )
	{
		int slot = (int)number;
		foreach ( var gui in guis )
			if ( gui.Slot == slot )
				return gui;
		return null;
	}
}
