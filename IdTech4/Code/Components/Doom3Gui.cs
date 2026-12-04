using IdTech4.Formats;
using IdTech4.Gui;
using Sandbox.UI;

namespace IdTech4;

/// <summary>
/// A Doom 3 GUI on a surface, drawn by the <see cref="Sandbox.WorldPanel"/> on the same object: a panel for each of its
/// windows, run by its own time. The object is placed so that the panel covers the GUI's 640 by 480 (see
/// <c>MapBuilder.AddGuis</c>). Only its file and the state the entity gives it are saved; the rest is made when it's
/// enabled. Like the game, it only runs while it could be seen: nearer than <see cref="DrawDistance"/> and in front.
/// Nothing reacts to the cursor or the use key yet; <see cref="Gui"/> has the windows' events for when it does.
/// </summary>
[Title( "Doom 3 GUI" ), Category( "Doom 3" ), Icon( "tv" )]
public sealed class Doom3Gui : Component, Component.ExecuteInEditor
{
	/// <summary>The size of a GUI's own coordinates, which cover the surface.</summary>
	public const float Width = 640, Height = 480;

	/// <summary>The root panels of world panels have a scale of 2, so a panel of 640 by 480 covers twice that.</summary>
	public static readonly Vector2 PanelSize = new( Width * 2, Height * 2 );

	[Property] public string Mount { get; set; } = "doom3";

	/// <summary>The <c>.gui</c> file.</summary>
	[Property] public string GuiPath { get; set; }

	/// <summary>The entity's keys that GUIs read: <c>gui_parm1</c> and on, and <c>gui_noninteractive</c>.</summary>
	[Property] public Dictionary<string, string> Parms { get; set; } = [];

	/// <summary>How far away it still runs and is drawn.</summary>
	[Property] public float DrawDistance { get; set; } = 2048;

	/// <summary>
	/// How many pixels across it has to be on screen to run and be drawn. Nothing can be made out in less, and the UI
	/// costs as much for a GUI a few pixels wide as for one that fills the screen.
	/// </summary>
	[Property] public float MinScreenSize { get; set; } = 16;

	/// <summary>The running GUI, once it's been made.</summary>
	public GuiInstance Gui { get; private set; }

	Panel root;
	GuiPanel desktop;
	bool failed;
	RealTimeSince hiddenSince;
	bool isShown;
	readonly GuiTextAtlas atlas = new();
	readonly List<GuiPanel> withText = [];
	readonly List<GuiVideo> videos = [];
	readonly GuiVideoSounds sounds = new();

	/// <summary>
	/// Whether the sound inside its videos is played, from the middle of the GUI (where the object is). Doom 3 never plays it (Doom3.exe skips
	/// RoQ sound chunks), and only id's and Nerve's logos have any; the game plays videos' sound from sound shaders.
	/// </summary>
	[Property] public bool PlayVideoSound { get; set; } = true;

	/// <summary>How loud the sound of its videos is.</summary>
	[Property, Range( 0, 1 )] public float VideoVolume { get; set; } = 1;

	IdTech4Mount GameMount => Sandbox.Mounting.Directory.Get( Mount ) as IdTech4Mount;

	protected override void OnDisabled()
	{
		sounds.Stop();
		atlas.Dispose();
		isShown = false;
		root?.Delete( true );
		root = null;
		desktop = null;
		Gui = null;
		failed = false;
	}

	/// <summary>The GUI's time: the scene's while playing, so that GUIs of the same file stay in step as in the game.</summary>
	static float Now => (Game.IsPlaying ? Time.Now : RealTime.Now) * 1000;

	protected override void OnUpdate()
	{
		if ( failed || !Build() )
			return;

		bool shown = IsShown();
		root.Style.Display = shown ? DisplayMode.Flex : DisplayMode.None;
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
		// Nothing changes between its ticks but the time materials are drawn at.
		if ( Gui.Tick( Now ) || !wasShown )
		{
			withText.Clear();
			videos.Clear();
			desktop.Sync( Vector2.Zero, new Rect( 0, 0, Width, Height ), withText, videos );
			atlas.Update( withText );
		}
		if ( PlayVideoSound )
			sounds.Update( videos, WorldPosition, VideoVolume );
		else
			sounds.Stop();
	}

	/// <summary>
	/// <c>resetCinematics</c>, from Doom3.exe (0x540ec0): the videos of the background of the window whose script it is
	/// start again from when they're next drawn.
	/// </summary>
	void OnGuiCommand( GuiWindow window, GuiCommand.Other command )
	{
		if ( !command.Name.Equals( "resetcinematics", StringComparison.OrdinalIgnoreCase ) || GameMount?.Guis is not { } resources )
			return;
		if ( resources.Material( window.Background.ReadText( window.Gui ) ) is { } material )
			foreach ( var video in material.Videos )
				video.Reset();
	}

	/// <summary>Makes the GUI and its panels once the mount and the world panel are ready. Gives whether they are.</summary>
	bool Build()
	{
		if ( root.IsValid() )
			return true;
		if ( GameMount is not { IsMounted: true, Guis: { } resources } )
			return false;
		if ( Components.Get<Sandbox.WorldPanel>()?.GetPanel() is not { } parent )
			return false;

		if ( Gui is null )
		{
			if ( resources.Load( GuiPath ) is not { } decl )
			{
				failed = true;
				return false;
			}
			Gui = new GuiInstance( decl, GuiState.FromEntity( Parms ?? [] ) ) { OnCommand = OnGuiCommand };
		}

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
		// space, but its layer came out a gamma step too dark (2026-12 engine), so it isn't used.
		parent.AddChild( root );
		desktop = GuiPanel.Create( Gui.Desktop, resources );
		root.AddChild( desktop );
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
		return pixels >= MinScreenSize;
	}
}
