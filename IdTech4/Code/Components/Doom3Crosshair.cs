using IdTech4.Gui;
using Sandbox.Diagnostics;
using Sandbox.UI;

namespace IdTech4;

/// <summary>
/// The local player's crosshair while a Doom 3 weapon is held: the game's own <c>guis/cursor.gui</c> of the weapon's game
/// (Resurrection of Evil's adds the grabber's spinner), run and drawn as the mount draws other GUIs.
/// </summary>
/// <remarks>
/// Facts, from the games' gamex86.dll (addresses base's unless d3xp's):
/// <list type="bullet">
/// <item>The player's spawn (0x10085b92..0x10085be3) sets the cursor GUI's state talkcursor 0, combatcursor "1", itemcursor
/// "0", guicursor "0"; base sets combatcursor nowhere else.</item>
/// <item>idPlayer::DrawHUD (0x10078fa0) draws it after the HUD unless the player has no weapon, the HUD isn't drawn (an
/// influence, a private camera view, a cinematic camera, g_showHud 0), or the view rests on a world GUI (+0x1c54, the
/// focus that UpdateFocus sets and clears once its focus time is up, 0x10071613..0x10071bec), and only if the weapon's
/// ShowCrosshair (0x100a1620) agrees. That compares the weapon's script state name (written by SetState, 0x100a1a17)
/// with "4", "5" and "3" (numbers made into strings), which no state is called, so it always agrees (inferred). dhewm3
/// -game d3xp agrees: the crosshair with the fists, during the shotgun's raise and after it,
/// with the grabber, and with the artifact.</item>
/// <item>Resurrection of Evil's DrawHUD (d3xp ~0x10086227): with the weapon's grabber state 1 or 2 (something grabbable
/// in its beam, or held), grabbercursor "1" and combatcursor "0", else the other way round (dhewm3: the spinner over
/// the box aimed at, the crosshair otherwise).</item>
/// <item>The GUI's 640 by 480 is drawn at 4:3 in the middle of the screen, scaled to its height, as the PDA here and as
/// dhewm3 draws it at 16:9 (the crosshair 15 by 15 pixels at 960 by 540: not stretched).</item>
/// </list>
/// Not done: the "hitTime" named event (idPlayer 0x10077160 sends it when the player's attack hurts something: the
/// red flash). In third person the GUI is moved to where the weapon aims, as Sandbox's crosshairs are (the game has no
/// third-person crosshair). While the player looks at a character with a name it's drawn whatever they hold, as the name on
/// the HUD is beside its ring for that (talkcursor, UpdateFocus 0x10071fec).
/// </remarks>
public sealed class Doom3Crosshair : GameObjectSystem<Doom3Crosshair>
{
	const string GuiFile = "guis/cursor.gui";
	const float Width = 640, Height = 480;
	const float LayoutHeight = 1080;

	public Doom3Crosshair( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 20, Update, "Doom3Crosshair" );
	}

	static readonly ProfileScope ScopeUpdate = new( "Doom3Crosshair.Update" );

	IdTech4Mount mount;
	GuiInstance gui;
	GameObject screen;
	Panel holder;
	GuiPanel desktop;
	readonly GuiTextAtlas atlas = new();
	readonly List<GuiPanel> withText = [];
	readonly List<GuiVideo> videos = [];
	bool changed;

	// What this frame's weapon asked for (see Want).
	Doom3Weapon wantedBy;
	Vector2 wantedAt;
	double wantedTime = -1;

	/// <summary>A Doom 3 weapon held by this machine's player draws its HUD this frame, with the crosshair at a point of the screen (pixels).</summary>
	internal void Want( Doom3Weapon weapon, Vector2 at )
	{
		wantedBy = weapon;
		wantedAt = at;
		wantedTime = Time.NowDouble;
	}

	/// <summary>
	/// The game's own <c>Hud.IsVisible( HudElement.Crosshair )</c> where it has one (Sandbox: game/addons/sandbox/Code/Utility/HUD.cs),
	/// found through the type library as the mount can't name the game's types (as <see cref="Doom3Ammo.GiveAmmo"/>); a game
	/// without it shows the crosshair. Kept here, with the scene: the mount outlives a game, whose methods can't be called once
	/// it has been left.
	/// </summary>
	internal bool GameShowsCrosshair()
	{
		if ( !crosshairQueryFound )
		{
			crosshairQueryFound = true;
			var element = TypeLibrary.GetType( "HudElement" );
			if ( element?.TargetType is { IsEnum: true } enumType && Enum.TryParse( enumType, "Crosshair", out var value ) )
			{
				crosshairElement = value;
				crosshairQuery = TypeLibrary.GetType( "Hud" )?.Methods.FirstOrDefault( x => x.Name == "IsVisible" && x.IsStatic
					&& x.ReturnType == typeof( bool ) && x.Parameters.Length == 1 && x.Parameters[0].ParameterType == enumType );
			}
		}
		return crosshairQuery is null || crosshairQuery.InvokeWithReturn<bool>( null, [crosshairElement] );
	}

	bool crosshairQueryFound;
	MethodDescription crosshairQuery;
	object crosshairElement;

	/// <summary>Whether it's shown now (tests).</summary>
	internal bool IsShown => screen.IsValid() && screen.Enabled;

	void Update()
	{
		var character = Doom3Talk.Get( Scene )?.Focused is { IsValid: true } focused ? focused : null;
		if ( wantedBy is null && character is null && !IsShown )
			return;
		using var _ = ScopeUpdate.Start();
		bool isHeld = wantedTime == Time.NowDouble && wantedBy.IsValid();
		bool show = !Scene.IsEditor && (isHeld || character is not null)
			&& Doom3GuiFocus.Get( Scene )?.Focused is null && Doom3Pda.Get( Scene )?.IsOpen != true;
		if ( !show || (isHeld ? wantedBy.Game : character.Game) is not { Guis: { } resources } game )
		{
			if ( screen.IsValid() && screen.Enabled )
				screen.Enabled = false;
			// A weapon that still wants it asks again (it does every frame)
			wantedBy = null;
			return;
		}
		// The next map takes its screen with the scene's other objects; this system stays.
		if ( mount != game || gui is null || !screen.IsValid() )
		{
			Destroy();
			mount = game;
			if ( resources.Load( GuiFile ) is not { } decl )
				return;
			gui = new GuiInstance( decl, new GuiState() ) { Fonts = resources.Font };
			// The player's spawn (0x10085b92)
			gui.State.Set( "talkcursor", "0" );
			gui.State.Set( "itemcursor", "0" );
			gui.State.Set( "guicursor", "0" );
			// The game's has always run without a character in view first: only from there does it change for one
			gui.State.Set( "combatcursor", "1" );
			gui.State.Set( "grabbercursor", "0" );
			gui.Tick( Time.Now * 1000 );
			Build( resources );
			changed = true;
		}
		screen.Enabled = true;

		if ( !isHeld )
			wantedAt = Screen.Size * 0.5f;
		bool grabbing = isHeld && wantedBy.GrabberShowsCursor;
		string combat = grabbing ? "0" : "1", grabber = grabbing ? "1" : "0", talk = character is null ? "0" : "1";
		if ( gui.State.Get( "combatcursor" ) != combat || gui.State.Get( "grabbercursor" ) != grabber || gui.State.Get( "talkcursor" ) != talk )
		{
			gui.State.Set( "combatcursor", combat );
			gui.State.Set( "grabbercursor", grabber );
			gui.State.Set( "talkcursor", talk );
			changed = true;
		}

		// Where it's drawn: the GUI's middle at the aim point, as a share of the screen (the middle in first person).
		holder.Style.Left = Length.Percent( wantedAt.x / MathF.Max( Screen.Width, 1 ) * 100 );
		holder.Style.Top = Length.Percent( wantedAt.y / MathF.Max( Screen.Height, 1 ) * 100 );

		if ( gui.Tick( Time.Now * 1000 ) || changed )
		{
			changed = false;
			withText.Clear();
			videos.Clear();
			desktop.Sync( Vector2.Zero, new Rect( 0, 0, Width, Height ), withText, videos );
			atlas.Update( withText );
		}
	}

	void Build( GuiResources resources )
	{
		screen = new GameObject( true, "Doom 3 crosshair" );
		screen.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		var panel = screen.AddComponent<ScreenPanel>();
		panel.AutoScreenScale = true;
		panel.ScaleStrategy = ScreenPanel.AutoScale.ConsistentHeight;
		panel.Scale = 1;
		// Under the PDA's screen (10000), which hides it anyway.
		panel.ZIndex = 100;
		var root = panel.GetPanel();
		root.Style.PointerEvents = PointerEvents.None;
		const float scale = LayoutHeight / Height;
		holder = new Panel();
		holder.Style.Position = PositionMode.Absolute;
		holder.Style.Width = Length.Pixels( Width );
		holder.Style.Height = Length.Pixels( Height );
		holder.Style.TransformOriginX = Length.Pixels( 0 );
		holder.Style.TransformOriginY = Length.Pixels( 0 );
		// Its middle on its place (a margin didn't move it: the box stayed at the place, seen in the editor).
		var transform = new PanelTransform();
		transform.AddTranslate( Length.Pixels( -Width * 0.5f * scale ), Length.Pixels( -Height * 0.5f * scale ) );
		transform.AddScale( scale );
		holder.Style.Transform = transform;
		holder.Style.PointerEvents = PointerEvents.None;
		root.AddChild( holder );
		desktop = GuiPanel.Create( gui.Desktop, resources );
		holder.AddChild( desktop );
	}

	void Destroy()
	{
		atlas.Dispose();
		if ( screen.IsValid() )
			screen.Destroy();
		screen = null;
		holder = null;
		desktop = null;
		gui = null;
	}

	public override void Dispose()
	{
		Destroy();
		base.Dispose();
	}
}
