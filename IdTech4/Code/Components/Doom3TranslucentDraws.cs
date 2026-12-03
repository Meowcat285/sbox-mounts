namespace IdTech4;

/// <summary>
/// Has the engine draw the map's translucent models (glass, haze, blended decals on models). The engine of 2026-12-03
/// (26.12.03-7874e90) left a new object whose model only blends out of what it draws: its flags said translucent and its
/// render object drew translucent, yet nothing was drawn until something changed its materials. A material override set
/// and taken off again is such a change, and it leaves nothing behind, so this does that once to each of them.
/// </summary>
/// <remarks>
/// Found on Mars City 1's windows, whose glass drew nothing at all, even with a pixel shader that gave solid red; after
/// this they draw as they did. Models made after the map has started are looked at every half second. It runs in the
/// editor too, where a map opened as a scene has the same trouble.
/// </remarks>
[Title( "Doom 3 Translucent Draws" ), Category( "Doom 3" ), Icon( "blur_on" )]
public sealed class Doom3TranslucentDraws : Component, Component.ExecuteInEditor
{
	readonly HashSet<SceneObject> done = [];
	TimeSince sinceLook;

	protected override void OnStart() => Look();

	protected override void OnUpdate()
	{
		if ( sinceLook > 0.5f )
			Look();
	}

	void Look()
	{
		sinceLook = 0;
		done.RemoveWhere( x => !x.IsValid() );
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			if ( renderer.SceneObject is not { } sceneObject || !sceneObject.IsValid() || renderer.MaterialOverride is not null || done.Contains( sceneObject ) )
				continue;
			if ( renderer.Model?.Materials.FirstOrDefault( IsTranslucent ) is not { } material )
				continue;
			sceneObject.SetMaterialOverride( material );
			sceneObject.SetMaterialOverride( null );
			done.Add( sceneObject );
		}
	}

	static bool IsTranslucent( Material material ) =>
		material is not null && material.Shader?.ResourcePath?.Contains( "idtech4/surface" ) == true && material.GetFeature( "F_BLEND" ) != 0;
}
