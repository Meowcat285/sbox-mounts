using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// The twelve shader parms of one model that isn't a map entity (a weapon's view or world model, a projectile's), and the
/// <see cref="LiveMaterial"/>s that draw them: each of its materials that reads parms gets one of its own, put in place by
/// index and given the parms again when they change (see <see cref="LiveMaterial"/>). Their time is the scene's (time
/// offset 0) unless the owner sets <see cref="SetTimeOffset"/>: parm 4 has to be on the same clock as the time its
/// materials read (<c>time + parm4</c>), and an fx stamps its models' parm 4 with the game's clock.
/// </summary>
sealed class Doom3ModelParms
{
	public readonly float[] Values = new float[Expression.ParmCount];

	ModelRenderer renderer;
	Model model;
	Material[] bases = [];
	LiveMaterial[] live = [];
	bool dirty = true;

	/// <summary>Seconds added to the scene's time for what its materials read as the time.</summary>
	float timeOffset;

	/// <summary>
	/// How far the offset may drift before the materials are given it again: a fiftieth of a second, as
	/// <see cref="Doom3ShaderParms"/> does for map entities (the game's clock and the scene's part by a little each frame).
	/// </summary>
	const float TimeOffsetSlack = 0.02f;

	/// <summary>Whether a material it drew reads the time, so an owner with an offset has to keep it current.</summary>
	public bool ReadsTime { get; private set; }

	/// <summary>The time its materials read becomes the scene's time plus this (seconds), from the next <see cref="Apply"/>.</summary>
	public void SetTimeOffset( float seconds )
	{
		if ( MathF.Abs( seconds - timeOffset ) < TimeOffsetSlack )
			return;
		timeOffset = seconds;
		dirty = true;
	}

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
			ReadsTime |= declared.ReadsTime;
			if ( live[i] is null )
			{
				live[i] = LiveMaterial.Build( mount, declared, Values, timeOffset );
				renderer.Materials.SetOverride( i, live[i].Material );
			}
			else if ( live[i].Update( mount, declared, Values, timeOffset ) )
			{
				renderer.Materials.SetOverride( i, live[i].Material );
			}
		}
	}

	/// <summary>
	/// For a model whose parms are set once when it's made and never change (a projectile's): each of its materials that reads
	/// parms is the one material shared for its declaration (<see cref="LiveMaterial.Shared"/>), and the parms are the
	/// renderer's attributes. Gives false, and changes nothing, if any of them can't be shared (its stage conditions read
	/// parms); then the model needs a <see cref="Doom3ModelParms"/> of its own.
	/// </summary>
	public static bool ShareFixed( ModelRenderer renderer, IdTech4Mount mount, IReadOnlyList<float> values )
	{
		if ( mount is null || renderer?.Model is not { } model )
			return false;
		var all = model.Materials;
		Span<int> indices = stackalloc int[Math.Min( all.Length, 64 )];
		Material[] shared = null;
		int count = 0;
		for ( int i = 0; i < all.Length && i < indices.Length; i++ )
		{
			if ( Doom3ShaderParms.DeclOf( mount, renderer.Materials.GetOverride( i ) ?? all[i] ) is not { HasParms: true } declared )
				continue;
			if ( LiveMaterial.Shared( mount, declared ) is not { } material )
				return false;
			shared ??= new Material[all.Length];
			shared[i] = material;
			indices[count++] = i;
		}
		foreach ( var i in indices[..count] )
			renderer.Materials.SetOverride( i, shared[i] );
		if ( count > 0 )
			LiveMaterial.SetAttributes( renderer.Attributes, values, 0 );
		return true;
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
