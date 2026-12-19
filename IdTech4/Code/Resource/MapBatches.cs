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

	/// <param name="Caster">Its owner in <see cref="Shadows"/>, or -1.</param>
	readonly record struct Placed( Part Part, Transform Transform, int Caster = -1 );

	readonly Dictionary<(Material Material, bool Shadows), List<Placed>> batches = [];

	/// <summary>Where what's batched is told whether it casts from both faces (null while the game runs).</summary>
	public ShadowFaces Shadows { get; init; }

	/// <summary>What's drawn after everything else, by material: see <see cref="BuildPostProcess"/>.</summary>
	readonly Dictionary<string, List<Placed>> postProcess = [];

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
		return material is not null && material.GetFeature( "F_TRANSLUCENT" ) == 0 && material.GetFeature( "F_HEAT_HAZE" ) == 0;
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
			if ( IsPostProcess( group.Key ) )
			{
				if ( PartOf( source, group ) is { } drawn )
				{
					if ( !postProcess.TryGetValue( group.Key, out var placedLast ) )
						postProcess[group.Key] = placedLast = [];
					placedLast.Add( new Placed( drawn, transform ) );
				}
				continue;
			}

			if ( !CanBatch( group.Key ) )
			{
				rest.AddRange( group );
				continue;
			}

			if ( PartOf( source, group ) is not { } part )
				continue;

			var decl = Decls.FindMaterial( group.Key );
			var batch = (mount.FindMaterial( group.Key ), decl.CastsShadows);
			if ( !batches.TryGetValue( batch, out var placed ) )
				batches[batch] = placed = [];
			placed.Add( new Placed( part, transform, AddCaster( part, transform, decl.CastsShadows ) ) );
		}
		return rest;
	}

	/// <summary>
	/// Splits what moves into what's drawn as usual and what's drawn after everything else, which needs a model of its
	/// own with bounds that are <see cref="Everywhere"/> (see <see cref="BuildPostProcess"/>).
	/// </summary>
	public (List<Surface3D> Others, List<Surface3D> Last) SplitPostProcess( IReadOnlyList<Surface3D> surfaces )
	{
		var rest = new List<Surface3D>();
		var last = new List<Surface3D>();
		foreach ( var surface in surfaces ?? [] )
			(IsPostProcess( surface.Material ) ? last : rest).Add( surface );
		return (rest, last);
	}

	/// <summary>The part for the surfaces of one material of something, made once for every copy of it.</summary>
	Part PartOf( object source, IGrouping<string, Surface3D> group )
	{
		var key = (source, group.Key);
		if ( !parts.TryGetValue( key, out var part ) )
			parts[key] = part = Build( group.ToArray(), Decls.FindMaterial( group.Key ) );
		return part;
	}

	/// <summary>Whether surfaces of a material are drawn after everything else, as the game draws them.</summary>
	bool IsPostProcess( string name ) => mount.IsDrawnLast( name );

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

	/// <summary>A placed part's triangles in <see cref="Shadows"/>, front as the aggregate draws them; its owner there, or -1.</summary>
	int AddCaster( Part part, Transform transform, bool casts )
	{
		if ( Shadows is null )
			return -1;
		int caster = Shadows.AddOwner();
		var positions = new Vector3[part.Vertices.Length];
		for ( int i = 0; i < positions.Length; i++ )
			positions[i] = transform.PointToWorld( part.Vertices[i].Position );
		// Mirrored, the aggregate turns the triangles around (see BuildAggregate), which keeps their fronts.
		var indices = part.Indices;
		if ( IsMirrored( transform ) )
		{
			indices = indices.ToArray();
			for ( int i = 0; i + 2 < indices.Length; i += 3 )
				(indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
		}
		Shadows.Add( caster, casts, positions, indices );
		return caster;
	}

	/// <summary>
	/// Makes the aggregates under a parent, as many for each material as it takes. What casts from both faces
	/// (<paramref name="twoSided"/>, by owner in <see cref="Shadows"/>) is one plain model per material instead: a shadow view
	/// that draws any aggregate two-sided leaves the engine's resident path for all of that view's aggregates and rebuilds
	/// its record memo every frame (~60 MiB/s of <c>Slot[]</c> on Mars City 1's track, ~20 collections in 12 s, however few
	/// aggregates it is), while two-sided models are drawn apart from them (S2).
	/// </summary>
	public void Build( GameObject parent, IReadOnlyDictionary<int, int> twoSided )
	{
		int limit = AggregateRenderer.MaxFragments;
		int count = 0;
		foreach ( var ((material, shadows), all) in batches )
		{
			var both = shadows ? all.Where( x => twoSided.ContainsKey( x.Caster ) ).ToArray() : [];
			if ( both.Length > 0 )
				BuildTwoSided( parent, $"{prefix}/twosided{count++}", material, both );
			var remaining = (both.Length > 0 ? all.Where( x => !twoSided.ContainsKey( x.Caster ) ).ToArray() : all.ToArray()).AsSpan();
			while ( !remaining.IsEmpty )
			{
				int taken = Math.Min( limit, remaining.Length );
				BuildAggregate( parent, $"{prefix}/aggregate{count++}", material, MapBuilder.ShadowsOf( shadows, false ), remaining[..taken] );
				remaining = remaining[taken..];
			}
		}
	}

	/// <summary>Placed parts of one material as one model in the world, which casts from both faces.</summary>
	void BuildTwoSided( GameObject parent, string name, Material material, ReadOnlySpan<Placed> placed )
	{
		var vertices = new List<MeshBuilder.Vertex>();
		var indices = new List<int>();
		foreach ( var (part, transform, _) in placed )
		{
			int start = vertices.Count;
			bool mirrored = IsMirrored( transform );
			foreach ( var vertex in part.Vertices )
				vertices.Add( ToWorld( vertex, transform, mirrored, false ) );
			for ( int i = 0; i < part.Indices.Length; i += 3 )
			{
				indices.Add( start + part.Indices[i] );
				indices.Add( start + part.Indices[mirrored ? i + 2 : i + 1] );
				indices.Add( start + part.Indices[mirrored ? i + 1 : i + 2] );
			}
		}
		var bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
		var mesh = new Mesh( material ) { Bounds = bounds };
		mesh.CreateVertexBuffer( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		var model = Model.Builder.WithName( name ).WithViewBounds( bounds ).AddMesh( mesh ).Create();
		Dependencies.Keep( model, [material] );
		kept.Add( model );

		var go = new GameObject( false, $"two-sided {material.Name}" ) { Parent = parent, LocalTransform = Transform.Zero, IsStatic = true };
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.TwoSided;
		go.Enabled = true;
	}

	static bool IsMirrored( Transform transform ) => transform.Scale.x * transform.Scale.y * transform.Scale.z < 0;

	/// <summary>Bounds that the camera is always in.</summary>
	public static readonly BBox Everywhere = new( new Vector3( -1e6f ), new Vector3( 1e6f ) );

	/// <summary>
	/// Makes one model of what's drawn after everything else (heat haze glass), in the world, as an object of its own
	/// that's made after the rest of the map. The game copies the screen once, after everything else is drawn, for what
	/// draws with it. The engine copies it for the first object in its translucent layer that reads it, and sorts that
	/// layer by how far the camera is from each object's bounds, farthest first, then by its place in the world's list,
	/// which is the order they were made in until something's removed (the last one is moved into its place).
	/// So what reads it is one object, and its bounds are everywhere so that the camera is always in them and it's last.
	/// Otherwise decals and other glass that are drawn after the copy, behind glass that's drawn after them, are lost.
	/// What moves (breakable glass, doors) has bounds like that too, so that whatever reads the screen is drawn last.
	/// That isn't enough for smoke the camera is inside, which ties with it, so the fog lights' list draws these objects
	/// itself over a copy of its own (<see cref="Doom3FogLights.DrawnLastTag"/>). The bounds still order them in views without
	/// that list, such as the editor's own camera, where haze doesn't bend.
	/// </summary>
	public void BuildPostProcess()
	{
		if ( postProcess.Count == 0 )
			return;

		var builder = Model.Builder.WithName( $"{prefix}/postprocess" );
		var materials = new List<Material>();
		bool shadows = false;
		// In the order that the game sorts them in, though that's the same for all of those that it copies the screen for.
		foreach ( var (name, placed) in postProcess.OrderBy( x => mount.SortOf( x.Key ) ) )
		{
			var vertices = new List<MeshBuilder.Vertex>();
			var indices = new List<int>();
			bool isDeformed = Decls.FindMaterial( name ).Deform is DeformKind.Sprite or DeformKind.Tube;
			foreach ( var (part, transform, _) in placed )
			{
				int start = vertices.Count;
				// The shader faces sprites and tubes to the camera itself, from their middles: mirrored, only those move.
				bool mirrored = IsMirrored( transform ) && !isDeformed;
				vertices.AddRange( part.Vertices.Select( x => ToWorld( x, transform, mirrored, isDeformed ) ) );
				for ( int i = 0; i < part.Indices.Length; i += 3 )
				{
					indices.Add( start + part.Indices[i] );
					indices.Add( start + part.Indices[mirrored ? i + 2 : i + 1] );
					indices.Add( start + part.Indices[mirrored ? i + 1 : i + 2] );
				}
			}

			var material = mount.FindMaterial( name );
			// The engine takes the object's bounds from its meshes' (not the model's view bounds).
			var mesh = new Mesh( material ) { Bounds = Everywhere };
			mesh.CreateVertexBuffer( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			builder.AddMesh( mesh );
			materials.Add( material );
			shadows |= Decls.FindMaterial( name ).CastsShadows;
		}

		var model = builder.Create();
		Dependencies.Keep( model, materials );
		kept.Add( model );

		var go = new GameObject( false, "post process" ) { IsStatic = true };
		// Drawn by the fog lights' list, over a copy of the frame (see Doom3FogLights.DrawnLastTag)
		go.Tags.Add( Doom3FogLights.DrawnLastTag );
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = shadows ? ModelRenderer.ShadowRenderType.On : ModelRenderer.ShadowRenderType.Off;
		go.Enabled = true;
	}

	/// <summary>A vertex of a part, where it is in the world.</summary>
	/// <param name="isDeformed">
	/// Whether it's a sprite's or a tube's, whose tangent is the way to its middle (see MeshBuilder.BuildVertices) and
	/// whose normal is the way a tube goes or the way to a sprite's middle from its first corner, so both are moved as
	/// distances rather than directions. Mirroring turns a tube's sides over, which its tangent's w holds.
	/// </param>
	static MeshBuilder.Vertex ToWorld( MeshBuilder.Vertex vertex, Transform transform, bool mirrored, bool isDeformed )
	{
		var tangent = transform.Rotation * ((Vector3)vertex.Tangent * transform.Scale);
		if ( !isDeformed )
			tangent = tangent.Normal;
		vertex.Position = transform.PointToWorld( vertex.Position );
		vertex.Normal = isDeformed ? transform.Rotation * (vertex.Normal * transform.Scale) : (transform.Rotation * (vertex.Normal / transform.Scale)).Normal;
		vertex.Tangent = new Vector4( tangent, mirrored ? -vertex.Tangent.w : vertex.Tangent.w );
		return vertex;
	}

	void BuildAggregate( GameObject parent, string name, Material material, ModelRenderer.ShadowRenderType shadows, ReadOnlySpan<Placed> placed )
	{
		// A fragment draws its part from its own start, which the draw adds to its indices.
		var vertexStarts = new Dictionary<Part, int>();
		var indexStarts = new Dictionary<(Part, bool), int>();
		var vertices = new List<MeshBuilder.Vertex>();
		var indices = new List<int>();
		var fragments = new List<AggregateFragmentInfo>( placed.Length );
		var bounds = placed[0].Part.Bounds.Transform( placed[0].Transform );

		foreach ( var (part, transform, _) in placed )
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
		renderer.RenderType = shadows;
		go.Enabled = true;
	}
}
