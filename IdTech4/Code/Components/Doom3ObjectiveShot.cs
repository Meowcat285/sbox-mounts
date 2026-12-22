using IdTech4.Gui;
using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// Takes the picture of an objective that the game has no image file for. Doom 3 renders those 250 ms after a map starts
/// (idObjective's camShot event, base gamex86.dll 0x1004b800) from the camera entity that the item's <c>camShot</c> names,
/// and writes them next to its other images; here one is rendered the first time a GUI shows it, kept in
/// memory, and let go with the map.
/// <para>
/// The map loader places one, disabled, where each such camera is. It's only enabled for the few frames the picture takes, so
/// one that isn't asked for costs nothing. Every machine takes its own.
/// </para>
/// </summary>
[Hide]
public sealed class Doom3ObjectiveShot : Component
{
	/// <summary>The game's view for it, about the shape of the places the GUIs show it in.</summary>
	static readonly Vector2Int Size = new( 640, 480 );

	/// <summary>Frames the camera draws: what a view first sees (shadow maps, particles) isn't all there in its first.</summary>
	const int Frames = 3;

	/// <summary>
	/// Seconds from turning the camera off to destroying it: the render thread may still be drawing a frame that has it, and
	/// a destroyed camera throws there.
	/// </summary>
	const float LetGoSeconds = 0.5f;

	static readonly ProfileScope ScopeStart = new( "Doom3ObjectiveShot.Start" );

	/// <summary>The image's path, as the objective gives it to the GUIs.</summary>
	[Property] public string Path { get; set; }

	Texture texture;
	GuiResources resources;
	CameraComponent camera;
	int drawn;

	/// <summary>Before a GUI shows an objective's picture: has it taken if it's one that has to be and hasn't been.</summary>
	internal static void Need( Scene scene, string path, GuiResources resources )
	{
		if ( string.IsNullOrEmpty( path ) || resources is null )
			return;
		// Disabled ones too, which Scene.GetAllComponents leaves out.
		var shot = scene.Components.GetAll<Doom3ObjectiveShot>( FindMode.EverythingInSelfAndDescendants )
			.FirstOrDefault( x => string.Equals( x.Path, path, StringComparison.OrdinalIgnoreCase ) );
		if ( shot is null || shot.texture is not null )
			return;
		using var _ = ScopeStart.Start();
		shot.texture = Texture.CreateRenderTarget().WithSize( Size ).WithInitialColor( Color.Black ).Create();
		shot.resources = resources;
		resources.SetPicture( path, shot.texture );
		shot.Enabled = true;
	}

	protected override void OnEnabled()
	{
		if ( texture is null )
			return;
		drawn = 0;
		// Not under this one, so that it outlives a map that goes meanwhile.
		var go = new GameObject( true, "Doom 3 objective camera" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Hidden;
		go.WorldTransform = WorldTransform;
		camera = go.AddComponent<CameraComponent>( false );
		camera.IsMainCamera = false;
		camera.RenderTarget = texture;
		camera.BackgroundColor = Color.Black;
		camera.FovAxis = CameraComponent.Axis.Horizontal;
		// idCameraView's fov when it has no key for it, which none of these has. The game widens it when it's set to a wide
		// screen (r_aspectRatio); this is its default, 4:3.
		camera.FieldOfView = 90;
		camera.ZNear = 3;
		camera.ZFar = Scene.Camera?.ZFar ?? 10000;
		camera.RenderExcludeTags.Add( "viewmodel" );
		camera.Enabled = true;
	}

	protected override void OnUpdate()
	{
		if ( ++drawn > Frames )
			Enabled = false;
	}

	protected override void OnDisabled()
	{
		if ( camera.IsValid() )
		{
			camera.Enabled = false;
			camera.AddComponent<TemporaryEffect>().DestroyAfterSeconds = LetGoSeconds;
		}
		camera = null;
	}

	protected override void OnDestroy()
	{
		resources?.SetPicture( Path, null );
		texture?.Dispose();
		texture = null;
	}
}
