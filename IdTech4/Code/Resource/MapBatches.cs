using System.Runtime.InteropServices;
using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// What doesn't move in a map, gathered by material into aggregates: each material is drawn in one go however many
/// places it's in, and each of those places is still culled on its own. Repeated models share their vertices.
/// </summary>
sealed class MapBatches( IdTech4Mount mount, string prefix, List<Resource> kept )
{
	/// <summary>Surfaces of one material, which are drawn and culled together.</summary>
	public sealed record Part( MeshBuilder.Vertex[] Vertices, int[] Indices, BBox Bounds );

	readonly record struct Placed( Part Part, Transform Transform );

	readonly Dictionary<(Material Material, bool Shadows), List<Placed>> batches = [];

	/// <summary>Parts of models that are placed more than once, by the model and material.</summary>
	readonly Dictionary<(object Source, string Material), Part> parts = [];

	Decls Decls => mount.Decls;

	/// <summary>
	/// Whether surfaces of a material can be drawn with others: they have to be solid, drawn as they are, and not
	/// sorted with what's behind them.
	/// </summary>
	public bool CanBatch( string name )
	{
		if ( Decls.FindMaterial( name ) is not { } decl || decl.Deform != DeformKind.None || decl.IsSky )
			return false;
		var material = mount.FindMaterial( name );
		return material is not null && material.GetFeature( "F_BLEND" ) == 0 && material.GetFeature( "F_HEAT_HAZE" ) == 0;
	}

	/// <summary>
	/// Adds the surfaces that can be batched, a part for each material, and gives those that can't, which are drawn as
	/// they were.
	/// </summary>
	/// <param name="source">What the surfaces are of, which those placed more than once share their parts by.</param>
	public List<Surface3D> Add( object source, IReadOnlyList<Surface3D> surfaces, Transform transform )
	{
		var rest = new List<Surface3D>();
		if ( surfaces is null )
			return rest;

		foreach ( var group in surfaces.GroupBy( x => x.Material ) )
		{
			if ( !CanBatch( group.Key ) )
			{
				rest.AddRange( group );
				continue;
			}

			var key = (source, group.Key);
			if ( !parts.TryGetValue( key, out var part ) )
				parts[key] = part = Build( group.ToArray(), Decls.FindMaterial( group.Key ) );
			if ( part is null )
				continue;

			var decl = Decls.FindMaterial( group.Key );
			var batch = (mount.FindMaterial( group.Key ), decl.CastsShadows);
			if ( !batches.TryGetValue( batch, out var placed ) )
				batches[batch] = placed = [];
			placed.Add( new Placed( part, transform ) );
		}
		return rest;
	}

	/// <summary>The surfaces of one material as one part, or null if there's nothing to them.</summary>
	static Part Build( Surface3D[] surfaces, MaterialDecl decl )
	{
		var vertices = new List<MeshBuilder.Vertex>();
		var indices = new List<int>();
		foreach ( var surface in surfaces )
		{
			if ( surface.Indices.Length == 0 )
				continue;
			int start = vertices.Count;
			vertices.AddRange( MeshBuilder.BuildVertices( surface, decl ) );
			foreach ( int index in MeshBuilder.FacingIndices( surface, decl ) )
				indices.Add( start + index );
		}
		if ( indices.Count == 0 )
			return null;

		var bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
		return new Part( vertices.ToArray(), indices.ToArray(), bounds );
	}

	/// <summary>Makes the aggregates under a parent, as many for each material as it takes.</summary>
	public void Build( GameObject parent )
	{
		int limit = AggregateRenderer.MaxFragments;
		int count = 0;
		foreach ( var ((material, shadows), placed) in batches )
		{
			var remaining = CollectionsMarshal.AsSpan( placed );
			while ( !remaining.IsEmpty )
			{
				int taken = Math.Min( limit, remaining.Length );
				BuildAggregate( parent, $"{prefix}/aggregate{count++}", material, shadows, remaining[..taken] );
				remaining = remaining[taken..];
			}
		}
	}

	static bool IsMirrored( Transform transform ) => transform.Scale.x * transform.Scale.y * transform.Scale.z < 0;

	void BuildAggregate( GameObject parent, string name, Material material, bool shadows, ReadOnlySpan<Placed> placed )
	{
		// A fragment draws its part from its own start, which the draw adds to its indices.
		var vertexStarts = new Dictionary<Part, int>();
		var indexStarts = new Dictionary<(Part, bool), int>();
		var vertices = new List<MeshBuilder.Vertex>();
		var indices = new List<int>();
		var fragments = new List<AggregateFragmentInfo>( placed.Length );
		var bounds = placed[0].Part.Bounds.Transform( placed[0].Transform );

		foreach ( var (part, transform) in placed )
		{
			if ( vertexStarts.TryAdd( part, vertices.Count ) )
				vertices.AddRange( part.Vertices );

			// Fragments share how they're culled, so those that are mirrored need their triangles turned around.
			bool mirrored = IsMirrored( transform );
			if ( indexStarts.TryAdd( (part, mirrored), indices.Count ) )
			{
				int start = indices.Count;
				indices.AddRange( part.Indices );
				if ( mirrored )
					for ( int i = start; i < indices.Count; i += 3 )
						(indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
			}

			fragments.Add( new AggregateFragmentInfo( part.Bounds ) { LocalTransform = transform } );
			bounds = bounds.AddBBox( part.Bounds.Transform( transform ) );
		}

		var mesh = new Mesh( material ) { Bounds = bounds };
		mesh.CreateVertexBuffer( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		// A mesh comes with one draw, which is the first fragment's.
		mesh.SetVertexRange( 0, placed[0].Part.Vertices.Length );
		mesh.SetIndexRange( 0, placed[0].Part.Indices.Length );
		for ( int i = 1; i < placed.Length; i++ )
		{
			var part = placed[i].Part;
			mesh.AddSubMesh( material, indexStarts[(part, IsMirrored( placed[i].Transform ))], part.Indices.Length, vertexStarts[part], part.Vertices.Length );
		}

		var model = Model.Builder.WithName( name ).WithViewBounds( bounds ).AddMesh( mesh ).Create();
		Dependencies.Keep( model, [material] );
		kept.Add( model );

		var go = new GameObject( false, $"aggregate {material.Name}" ) { Parent = parent, LocalTransform = Transform.Zero, IsStatic = true };
		var renderer = go.AddComponent<AggregateRenderer>();
		renderer.Model = model;
		renderer.Fragments = fragments;
		renderer.CastShadows = shadows;
		go.Enabled = true;
	}
}
