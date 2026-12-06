using Sandbox.Rendering;

namespace IdTech4;

/// <summary>
/// Copies what each camera has drawn once the opaque scene and the sky are done, for heat haze, which bends that copy as
/// the game bends its <c>_currentRender</c>. The engine makes no copy of the frame for models itself, and what it binds
/// under its own name is another view's or the UI's, so this copy has a name of the mount's own (<see cref="Attribute"/>,
/// which the mount's surface shader reads).
/// </summary>
/// <remarks>
/// The game copies the screen for the first surface that reads it, after the decals and glass sorted before it; this copy
/// is taken before anything translucent. Views of cameras that aren't components (the editor's) get no copy, and heat
/// haze draws there as any translucent surface does. On a map with fog or blend lights the fog pass draws what reads the
/// copy itself, after its blit, over a copy of its own taken then (see <see cref="Doom3FogLights.DrawnLastTag"/>).
/// </remarks>
[Title( "Doom 3 Frame Copy" ), Category( "Doom 3" ), Icon( "content_copy" )]
public sealed class Doom3FrameCopy : Component
{
	/// <summary>What the copy is bound as. Keep in step with the mount's surface shader.</summary>
	public const string Attribute = "Doom3FrameCopy";

	CommandList copy;
	readonly HashSet<CameraComponent> cameras = [];

	protected override void OnEnabled()
	{
		copy = new CommandList( "Doom 3 frame copy" );
		copy.Attributes.GrabFrameTexture( Attribute );
	}

	protected override void OnPreRender()
	{
		// Cameras come and go (the player's is made after the map), so each is given the copy when it's first seen
		foreach ( var camera in Scene.GetAllComponents<CameraComponent>() )
		{
			if ( cameras.Add( camera ) )
				camera.AddCommandList( copy, Stage.AfterSkybox, 0 );
		}
		cameras.RemoveWhere( x => !x.IsValid() );
	}

	protected override void OnDisabled()
	{
		foreach ( var camera in cameras )
		{
			if ( camera.IsValid() )
				camera.RemoveCommandList( copy );
		}
		cameras.Clear();
		copy = null;
	}
}
