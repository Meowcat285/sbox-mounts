using IdTech4.Gui;
using Sandbox.Diagnostics;
using Sandbox.UI;

namespace IdTech4;

/// <summary>A GUI surface of a skinned mesh: the joint that moves it, its material's <c>guiSurf</c>, and where the GUI is in the joint's space.</summary>
internal readonly record struct GuiScreenSurface( string Joint, string GuiSurf, Transform Placement );

/// <summary>
/// A Doom 3 GUI on a screen of a weapon's view model (a surface whose material has <c>guiSurf</c>), drawn by the
/// <see cref="Sandbox.WorldPanel"/> on the same object, in the view model's layer, and put where the surface is drawn
/// every frame by <see cref="Doom3WeaponView"/>: on the joint that moves it, as posed, with the squash that gives the view
/// model the game's field of view. The weapon's own GUI (its def's <c>gui</c>, for <c>guiSurf entity</c>) is the
/// weapon's (<see cref="Doom3Weapon.EntityGui"/>), fed by its script and the ammo (UpdateGUI); a GUI the material names
/// (the PDA's <c>guis/lvlmaps/genericmap.gui</c>) is the screen's own. Local to the machine whose view model it is: nothing
/// of it is networked, as only the player holding the weapon sees its view model.
/// </summary>
[Title( "Doom 3 Weapon Screen" ), Category( "Doom 3" ), Icon( "smart_screen" )]
public sealed class Doom3WeaponScreen : Component
{
	internal Doom3Weapon Weapon { get; set; }

	/// <summary>The bone of the view model that moves the surface.</summary>
	internal string Joint { get; set; }

	/// <summary>Where the GUI is in the joint's space, as <c>MapBuilder.GuiPlacement</c> gives it.</summary>
	internal Transform Placement { get; set; }

	/// <summary>The file of a GUI the material names, or null for the weapon's own GUI.</summary>
	internal string FileGui { get; set; }

	GuiInstance own;
	bool ownFailed;
	GuiInstance shown;
	Panel root;
	GuiPanel desktop;
	bool fresh;
	bool placed;
	readonly GuiTextAtlas atlas = new() { SteadySeconds = 0 };
	readonly List<GuiPanel> withText = [];
	readonly List<GuiVideo> videos = [];

	/// <summary>How long, in seconds, the screen must want other halvings before the text is drawn again with them.</summary>
	const float HalvingsHoldTime = 0.5f;

	/// <summary>How long, in seconds after it's placed, the screen's halvings follow it at once (its weapon's raise).</summary>
	const float RaiseTime = 1;

	bool hasHalvings;
	float placedSince;
	(int Across, int Down) pendingHalvings;
	float pendingSince;

	/// <summary>The skew last put on the root panel (see <see cref="Place"/>).</summary>
	float skew = float.NaN;

	static readonly ProfileScope ScopeUpdate = new( "Doom3WeaponScreen.Update" );
	static readonly ProfileScope ScopePlace = new( "Doom3WeaponScreen.Place" );

	/// <summary>The GUI it shows now: the weapon's (made new each time the weapon is taken out, as the game makes it), or its own.</summary>
	GuiInstance Current
	{
		get
		{
			if ( FileGui is null )
				return Weapon.IsValid() ? Weapon.EntityGui : null;
			if ( own is null && !ownFailed && Weapon?.Game is { IsMounted: true, Guis: { } resources } )
			{
				if ( resources.Load( FileGui ) is { } decl )
					own = new GuiInstance( decl, new GuiState() ) { Fonts = resources.Font };
				else
					ownFailed = true;
			}
			return own;
		}
	}

	/// <summary>The GUI's time: the scene's, as the game draws a GUI surface at its view's time.</summary>
	static float Now => Time.Now * 1000;

	protected override void OnDisabled()
	{
		atlas.Dispose();
		root?.Delete( true );
		root = null;
		desktop = null;
		shown = null;
		placed = false;
		hasHalvings = false;
	}

	protected override void OnUpdate()
	{
		using var _ = ScopeUpdate.Start();
		var gui = Current;
		if ( gui != shown )
		{
			root?.Delete( true );
			root = null;
			desktop = null;
			shown = null;
		}
		if ( gui is null || !Build( gui ) )
			return;

		// Drawn and run only once it's been put on its surface (the frame the view model is made it isn't yet).
		root.Style.Display = placed ? DisplayMode.Flex : DisplayMode.None;
		if ( !placed )
			return;
		bool ticked = gui.Tick( Now );
		if ( ticked || fresh )
		{
			fresh = false;
			withText.Clear();
			videos.Clear();
			desktop.Sync( Vector2.Zero, new Rect( 0, 0, Doom3Gui.Width, Doom3Gui.Height ), withText, videos );
			atlas.Update( withText );
		}
	}

	bool Build( GuiInstance gui )
	{
		if ( Components.Get<Sandbox.WorldPanel>()?.GetPanel() is not { } parent || Weapon?.Game?.Guis is not { } resources )
			return false;
		// The world panel makes a new root panel each time it's enabled, and deletes the old one.
		if ( root.IsValid() && root.Parent == parent )
			return true;
		root?.Delete( true );
		root = new Panel();
		root.Style.Position = PositionMode.Absolute;
		root.Style.Left = 0;
		root.Style.Top = 0;
		root.Style.Width = Length.Pixels( Doom3Gui.Width );
		root.Style.Height = Length.Pixels( Doom3Gui.Height );
		root.Style.OverflowX = root.Style.OverflowY = OverflowMode.Clip;
		root.Style.PointerEvents = PointerEvents.None;
		root.Style.TransformOriginX = Length.Percent( 50 );
		root.Style.TransformOriginY = Length.Percent( 50 );
		parent.AddChild( root );
		desktop = GuiPanel.Create( gui.Desktop, resources );
		root.AddChild( desktop );
		shown = gui;
		fresh = true;
		skew = float.NaN;
		return true;
	}

	/// <summary>
	/// Halves the text to the size the screen shows it (<see cref="GuiTextAtlas.Halvings"/>), each way: how many screen pixels
	/// a GUI unit takes along the GUI's top edge (<paramref name="across"/>) and side (<paramref name="down"/>), about its
	/// middle. Weapon screens are seen at a slant, so one way is squeezed: the machinegun's is about 0.2 pixels a unit across
	/// and 0.1 down in the editor's 1138x630 view.
	/// </summary>
	void FitText( Vector3 middle, Vector3 across, Vector3 down )
	{
		if ( Scene.Camera is not { } camera )
			return;
		var left = camera.PointToScreenPixels( middle - across * 0.5f, out bool behind1 );
		var right = camera.PointToScreenPixels( middle + across * 0.5f, out bool behind2 );
		var top = camera.PointToScreenPixels( middle - down * 0.5f, out bool behind3 );
		var bottom = camera.PointToScreenPixels( middle + down * 0.5f, out bool behind4 );
		if ( behind1 || behind2 || behind3 || behind4 )
			return;
		var current = atlas.Halvings;
		var wanted = (GuiTextAtlas.HalvingsFor( left.Distance( right ) / Doom3Gui.Width, current.Across ),
			GuiTextAtlas.HalvingsFor( top.Distance( bottom ) / Doom3Gui.Height, current.Down ));
		// Changed only once the screen has been wanted at another size for a while: a fire or reload animation swings the
		// screen through other sizes and slants for a fraction of a second and back, which would draw the text again two or
		// three times at other halvings within half a second (the plasma gun's screen seen to flicker from firing to idle).
		// While the weapon's still coming up (the first second it's placed, longer than the raises' few tenths) it follows the
		// screen at once, as the raise brings it from below the view to its idle size.
		float now = RealTime.Now;
		if ( !hasHalvings )
		{
			hasHalvings = true;
			placedSince = now;
		}
		if ( wanted == current || now - placedSince < RaiseTime )
		{
			atlas.Halvings = wanted;
			pendingHalvings = wanted;
			pendingSince = now;
			return;
		}
		if ( wanted != pendingHalvings )
		{
			pendingHalvings = wanted;
			pendingSince = now;
		}
		else if ( now - pendingSince >= HalvingsHoldTime )
			atlas.Halvings = wanted;
	}

	/// <summary>
	/// Put it where its surface is drawn: <paramref name="joint"/> is the joint as posed this frame in the model's space,
	/// <paramref name="model"/> the view model's transform with its squash. The squash scales the view's sideways and up
	/// directions, so a screen whose sides aren't both square to the view becomes a parallelogram: the object takes the
	/// rectangle (along the GUI's top edge and square to it) and the root panel is skewed by the rest, about its middle.
	/// </summary>
	internal void Place( Transform model, Transform joint, bool visible )
	{
		using var _ = ScopePlace.Start();
		placed = visible;
		if ( !visible )
		{
			if ( root.IsValid() )
				root.Style.Display = DisplayMode.None;
			// Shown again, it's raised again.
			hasHalvings = false;
			return;
		}
		float unitsAcross = Doom3Gui.PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale;
		float unitsDown = Doom3Gui.PanelSize.y * Sandbox.UI.WorldPanel.ScreenToWorldScale;
		var p = Placement;
		// The GUI's middle and its whole width and height, in the joint's space: a world panel draws its x along its right
		// and its y along its down.
		var across = p.Rotation.Right * (p.Scale.y * unitsAcross);
		var down = p.Rotation.Down * (p.Scale.z * unitsDown);
		var middle = model.PointToWorld( joint.PointToWorld( p.Position ) );
		var a = model.Rotation * (joint.Rotation * across * model.Scale);
		var d = model.Rotation * (joint.Rotation * down * model.Scale);
		float aa = a.LengthSquared;
		if ( aa < 1e-10f )
			return;
		float c = Vector3.Dot( d, a ) / aa;
		var square = d - a * c;
		// Faces the way that makes its right the top edge (Rotation.LookAt's left is up × forward).
		var front = Vector3.Cross( a, square );
		if ( front.LengthSquared < 1e-12f || square.LengthSquared < 1e-10f )
			return;
		var transform = new Transform( middle, Rotation.LookAt( front.Normal, -square.Normal ), new Vector3( 1, a.Length / unitsAcross, square.Length / unitsDown ) );
		WorldTransform = transform;
		// The panel takes the object's transform in its own OnPreRender, which may have run already this frame.
		if ( Components.Get<Sandbox.WorldPanel>()?.GetPanel() is Sandbox.UI.WorldPanel panel )
			panel.Transform = transform;

		FitText( middle, a, d );

		// A GUI point (u, v) is at the top-left corner + a·u/640 + d·v/480 = the rectangle's own point (u + k·v, v), k = 640c/480.
		float k = c * Doom3Gui.Width / Doom3Gui.Height;
		if ( root.IsValid() && (float.IsNaN( skew ) || MathF.Abs( k - skew ) > 1e-4f) )
		{
			skew = k;
			if ( MathF.Abs( k ) < 1e-4f )
				root.Style.Transform = null;
			else
			{
				var built = new PanelTransform();
				built.AddSkew( MathF.Atan( k ).RadianToDegree(), 0, 0 );
				root.Style.Transform = built;
			}
		}
	}
}
