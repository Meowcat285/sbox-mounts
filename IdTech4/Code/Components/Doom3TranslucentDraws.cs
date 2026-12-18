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

	/// <summary>
	/// Scene objects already found to have no blended mount material, with the model that was looked at: they're passed over
	/// until their model changes (looking again would read each material's shader path, a new string each time, every half
	/// second).
	/// </summary>
	readonly Dictionary<SceneObject, Model> plain = [];
	TimeSince sinceLook;

	static readonly Predicate<SceneObject> IsGone = x => !x.IsValid();
	readonly List<SceneObject> gone = [];

	/// <summary>Profiler scope for the pass over every model renderer, every half second.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeLook = new( "Doom3TranslucentDraws.Look" );

	protected override void OnStart() => Look();

	protected override void OnUpdate()
	{
		if ( sinceLook > 0.5f )
			Look();
	}

	void Look()
	{
		using var profile = ScopeLook.Start();
		sinceLook = 0;
		done.RemoveWhere( IsGone );
		if ( plain.Count > 0 )
		{
			gone.Clear();
			foreach ( var sceneObject in plain.Keys )
				if ( !sceneObject.IsValid() )
					gone.Add( sceneObject );
			foreach ( var sceneObject in gone )
				plain.Remove( sceneObject );
		}
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			if ( renderer.SceneObject is not { } sceneObject || !sceneObject.IsValid() || done.Contains( sceneObject ) )
				continue;
			if ( plain.TryGetValue( sceneObject, out var looked ) && looked == renderer.Model )
				continue;
			if ( Reclassify( renderer ) )
			{
				done.Add( sceneObject );
				plain.Remove( sceneObject );
			}
			else if ( renderer.MaterialOverride is null && renderer.Model is { } model && !HasTranslucent( model ) )
				plain[sceneObject] = model;
		}
	}

	static bool HasTranslucent( Model model )
	{
		foreach ( var material in model.Materials )
			if ( IsTranslucent( material ) )
				return true;
		return false;
	}

	/// <summary>
	/// Has the engine sort a renderer's blended mount draws as translucent. Gives whether it was done (it has a scene object,
	/// no whole-model override, and a blended mount material); a renderer whose scene object is made again needs it again.
	/// </summary>
	/// <remarks>
	/// The engine of 2026-12-07 (26.12.07-8f92082) takes whether a draw blends from the model's material, by native's flags for
	/// the draw (<c>SceneObject.GetDraws</c>, which for a model built at run time say opaque) or from the material's
	/// <c>IsTranslucent</c> as the renderer reads it (<c>BackendMaterial.IsTranslucent</c>: the features <c>F_TRANSLUCENT</c> or
	/// <c>F_ADDITIVE_BLEND</c>, or a <c>translucent</c> attribute of the compiled material or of its shader's compiled combos;
	/// a material made in code has neither, so this shader's <c>F_BLEND</c> and the <c>translucent</c> attribute that
	/// MaterialBuilder sets aren't seen). So every Doom 3 draw counted as opaque. Opaque draws of a view model (overlay) go into
	/// the overlay depth prepass, which writes their depth and the overlay stencil before the world: the world's prepass and
	/// colour pass then leave those pixels out, the sky (and terrain, which doesn't test that stencil) shows there, and the
	/// blended surface adds its glow on top of that, not of the world. In the world, an opaque-counted blended surface writes
	/// depth in the prepass and hides what's behind it. A whole-model override set and cleared gives every draw draw data of
	/// its own, whose flags are then read from its material's <c>translucent</c> attribute, which MaterialBuilder sets: the
	/// draws are then translucent, kept out of the prepasses and drawn back to front after the opaque ones.
	/// </remarks>
	internal static bool Reclassify( ModelRenderer renderer )
	{
		if ( !renderer.IsValid() || renderer.SceneObject is not { } sceneObject || !sceneObject.IsValid() || renderer.MaterialOverride is not null )
			return false;
		if ( renderer.Model?.Materials.FirstOrDefault( IsTranslucent ) is not { } material )
			return false;
		sceneObject.SetMaterialOverride( material );
		sceneObject.SetMaterialOverride( null );
		return true;
	}

	/// <summary>Whether a material is the mount's surface shader blending; kept per material (its shader path is a new string each time it's read).</summary>
	static bool IsTranslucent( Material material )
	{
		if ( material is null )
			return false;
		if ( translucent.TryGetValue( material, out var known ) )
			return known == Yes;
		bool blends = material.Shader?.ResourcePath?.Contains( "idtech4/surface" ) == true && material.GetFeature( "F_BLEND" ) != 0;
		translucent.AddOrUpdate( material, blends ? Yes : No );
		return blends;
	}

	/// <summary>Material to whether it blends (<see cref="Yes"/> or <see cref="No"/>), without keeping the material alive.</summary>
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Material, object> translucent = new();
	static readonly object Yes = new(), No = new();
}
