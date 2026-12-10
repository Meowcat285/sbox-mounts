using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// The twelve shader parms of one model that isn't a map entity (a weapon's view or world model, a projectile's), and the
/// <see cref="LiveMaterial"/>s that draw them: each of its materials that reads parms gets one of its own, put in place by
/// index and given the parms again when they change (see <see cref="LiveMaterial"/>). Their time is the scene's (time
/// offset 0).
/// </summary>
sealed class Doom3ModelParms
{
	public readonly float[] Values = new float[Expression.ParmCount];

	ModelRenderer renderer;
	Model model;
	Material[] bases = [];
	LiveMaterial[] live = [];
	bool dirty = true;

	public Doom3ModelParms() => Reset();

	/// <summary>As a new render entity has them: parms 0 to 3 are 1, the rest 0.</summary>
	public void Reset()
	{
		for ( int i = 0; i < Values.Length; i++ )
			Values[i] = Expression.DefaultParm( i );
		dirty = true;
	}

	public void Set( int index, float value )
	{
		if ( index < 0 || index >= Values.Length || Values[index] == value )
			return;
		Values[index] = value;
		dirty = true;
	}

	/// <summary>
	/// Takes a renderer's materials as they are now (its model's, or its skin's by per-index overrides) as the ones the
	/// parms are drawn into. Called when the model is made and after each skin change.
	/// </summary>
	public void Bind( ModelRenderer target )
	{
		Release();
		renderer = target;
		model = target?.Model;
		if ( model is null )
			return;
		var all = model.Materials;
		bases = new Material[all.Length];
		live = new LiveMaterial[all.Length];
		for ( int i = 0; i < all.Length; i++ )
			bases[i] = target.Materials.GetOverride( i ) ?? all[i];
		dirty = true;
	}

	/// <summary>Puts the parms into the materials that read them, if they changed.</summary>
	public void Apply( IdTech4Mount mount )
	{
		if ( !dirty || mount is null || !renderer.IsValid() || renderer.Model != model || model is null )
			return;
		dirty = false;
		for ( int i = 0; i < bases.Length; i++ )
		{
			if ( Doom3ShaderParms.DeclOf( mount, bases[i] ) is not { HasParms: true } declared )
				continue;
			if ( live[i] is null )
			{
				live[i] = LiveMaterial.Build( mount, declared, Values, 0 );
				renderer.Materials.SetOverride( i, live[i].Material );
			}
			else if ( live[i].Update( mount, declared, Values, 0 ) )
			{
				renderer.Materials.SetOverride( i, live[i].Material );
			}
		}
	}

	/// <summary>Puts back the materials it replaced and lets its live materials go.</summary>
	public void Release()
	{
		for ( int i = 0; i < live.Length; i++ )
		{
			if ( live[i] is null )
				continue;
			if ( renderer.IsValid() && renderer.Model == model )
				renderer.Materials.SetOverride( i, bases[i] == model.Materials[i] ? null : bases[i] );
			live[i].Release();
			live[i] = null;
		}
		renderer = null;
		model = null;
		bases = [];
		live = [];
	}
}
