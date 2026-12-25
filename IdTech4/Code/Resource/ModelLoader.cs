using System.Runtime.InteropServices;
using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Adds surfaces to a model, along with the skins that it has.
/// </summary>
/// <param name="hasTraces">Whether traces hit what's seen, which they needn't for what collides with something else.</param>
/// <param name="bounds">The bounds of every mesh, if not where its surface is: the engine culls and sorts by them.</param>
/// <param name="hasGroupsWithoutLast">Whether it has material groups without what's drawn last: see <see cref="GroupWithoutLast"/>.</param>
sealed class MeshBuilder( IdTech4Mount mount, ModelBuilder builder, bool hasTraces = true, BBox? bounds = null, bool hasGroupsWithoutLast = true )
{
	[StructLayout( LayoutKind.Sequential )]
	internal struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 TexCoord;
		[VertexLayout.Color] public Color32 Color;
	}

	[StructLayout( LayoutKind.Sequential )]
	struct SkinnedVertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 TexCoord;
		[VertexLayout.Color] public Color32 Color;
		[VertexLayout.BlendIndices] public Color32 BlendIndices;
		[VertexLayout.BlendWeight] public Color32 BlendWeights;
	}

	readonly List<Material> used = [];

	/// <summary>What the model has to keep.</summary>
	public IEnumerable<Material> Materials => used;

	public void Add( IReadOnlyList<Surface3D> surfaces, Func<IReadOnlyList<string>, IReadOnlyList<SkinDecl>> findSkins )
	{
		// The engine draws what's translucent in a model in order, which is the game's sort (decals before glass).
		var names = surfaces.Select( x => x.Material ).Distinct().OrderBy( mount.SortOf ).ToArray();
		var skins = findSkins( names );
		var defaults = new List<(string Name, Material Material)>();

		foreach ( var name in names )
		{
			var material = mount.FindMaterial( name );
			// Skins can have something there that's otherwise never seen.
			if ( material is null && !skins.Any( x => ModelSkins.Map( x, name ) is var mapped && mapped != name && mount.Decls.FindMaterial( mapped ) is { IsInvisible: false } ) )
				continue;

			defaults.Add( (name, material ?? mount.Invisible) );
			foreach ( var surface in surfaces.Where( x => x.Material == name ) )
				AddSurface( surface, mount.Decls.FindMaterial( name ), material ?? mount.Invisible );
		}

		used.AddRange( defaults.Select( x => x.Material ) );
		bool hasLast = hasGroupsWithoutLast && defaults.Any( x => mount.IsDrawnLast( x.Name ) );
		if ( (skins.Count == 0 && !hasLast) || defaults.Count == 0 )
			return;

		var distinct = defaults.DistinctBy( x => x.Material ).ToArray();
		AddGroup( "default", distinct.Select( x => (x.Name, x.Material) ).ToArray() );
		foreach ( var skin in skins )
		{
			var replaced = distinct.Select( x => ModelSkins.Map( skin, x.Name ) is var mapped && mapped == x.Name ? (x.Name, x.Material) : (mapped, mount.FindMaterial( mapped ) ?? mount.Invisible) ).ToArray();
			used.AddRange( replaced.Select( x => x.Item2 ) );
			AddGroup( skin.Name.StartsWith( "skins/" ) ? skin.Name["skins/".Length..] : skin.Name, replaced );
		}

		// Each group again without what's drawn last, which the map draws apart from the rest (see GroupWithoutLast).
		void AddGroup( string name, (string Name, Material Material)[] materials )
		{
			builder.AddMaterialGroup( name ).AddMaterials( materials.Select( x => x.Material ).ToArray() );
			if ( hasLast )
				builder.AddMaterialGroup( GroupWithoutLast( name ) ).AddMaterials( materials.Select( x => mount.IsDrawnLast( x.Name ) ? mount.Invisible : x.Material ).ToArray() );
		}
	}

	/// <summary>
	/// The material group that's like another but leaves out what's drawn after everything else (heat haze glass). A
	/// map draws those surfaces of what moves on their own, so that they're drawn last (see MapBatches.BuildPostProcess).
	/// Models only have these groups if they have such surfaces.
	/// </summary>
	public static string GroupWithoutLast( string group ) => group is null or "" or "default" ? "nopostprocess" : $"{group}_nopostprocess";

	void AddSurface( Surface3D surface, MaterialDecl decl, Material material )
	{
		if ( decl?.Deform == DeformKind.EyeBall )
			surface = Deform.Eyes( surface );
		if ( surface.Indices.Length == 0 )
			return;

		// A skinned model is skinned by the engine's compute pass, which packs normals and tangents as unit directions (the
		// corner, size and middle the shader's sprite and tube deforms read don't survive), and the surface shader's vertex
		// deform doesn't run on it (D_CS_VERTEX_ANIMATION). So a skinned sprite or tube keeps its own vertices, frames and
		// triangles: the game's own triangles on unturned corners that don't go around (a view weapon's muzzle flash: texture
		// coordinates (0,1), (0,0), (1,1), (1,0)) draw two lobes with a wedge missing.
		bool deformed = surface.Weights is null;
		var vertices = BuildVertices( surface, decl, deformed );
		var indices = FacingIndices( surface, decl, deformed );

		var meshBounds = BBox.FromPoints( surface.Positions );
		if ( decl?.Deform is DeformKind.Sprite or DeformKind.Tube )
			meshBounds = meshBounds.Grow( meshBounds.Size.Length / 2 );

		var mesh = new Mesh( material ) { Bounds = bounds ?? meshBounds };
		if ( surface.Weights is { } weights )
		{
			var skinned = vertices.Select( ( x, i ) => Skin( x, weights[i] ) ).ToArray();
			mesh.CreateVertexBuffer<SkinnedVertex>( skinned.Length, skinned );
		}
		else
		{
			mesh.CreateVertexBuffer<Vertex>( vertices.Length, vertices );
		}
		mesh.CreateIndexBuffer( indices.Length, indices );
		builder.AddMesh( mesh );

		if ( hasTraces && (decl is null || !decl.IsNonSolid) )
			builder.AddTraceMesh( surface.Positions, surface.Indices );
	}

	/// <summary>
	/// A surface's triangles, turned around for what's only seen from behind. A sprite's are the game's own (see
	/// <see cref="Deform.SpriteIndices"/>); sprites are drawn from both sides, so which way they wind doesn't matter.
	/// </summary>
	internal static int[] FacingIndices( Surface3D surface, MaterialDecl decl, bool deformed = true ) =>
		deformed && decl?.Deform == DeformKind.Sprite ? Deform.SpriteIndices( surface )
		: decl?.IsBackSided == true && !decl.IsTwoSided ? surface.Indices.Chunk( 3 ).SelectMany( x => new[] { x[0], x[2], x[1] } ).ToArray() : surface.Indices;

	internal static Vertex[] BuildVertices( Surface3D surface, MaterialDecl decl, bool deformed = true )
	{
		var (normals, tangents) = surface.BuildFrames( decl?.HasUnsmoothedTangents == true );
		var vertices = new Vertex[surface.Positions.Length];
		for ( int i = 0; i < vertices.Length; i++ )
		{
			vertices[i] = new Vertex
			{
				Position = surface.Positions[i],
				Normal = normals[i],
				Tangent = tangents[i],
				TexCoord = surface.TexCoords[i],
				Color = surface.Colors?[i] ?? Color32.White
			};
		}

		// The shader takes these from where the normals and tangents are, as it has no use for those.
		if ( !deformed )
			return vertices;
		if ( decl?.Deform == DeformKind.Sprite )
		{
			var sprites = Deform.Sprites( surface );
			for ( int i = 0; i < vertices.Length; i++ )
				(vertices[i].Tangent, vertices[i].Normal) = (new Vector4( sprites[i].Offset, sprites[i].Corner ), sprites[i].First);
		}
		else if ( decl?.Deform == DeformKind.Tube )
		{
			var ends = Deform.Tubes( surface );
			for ( int i = 0; i < vertices.Length; i++ )
				(vertices[i].Tangent, vertices[i].Normal) = (new Vector4( ends[i].Offset, ends[i].Side ), ends[i].Axis);
		}
		return vertices;
	}

	static SkinnedVertex Skin( Vertex vertex, (int Joint, float Weight)[] weights )
	{
		Span<byte> joints = [0, 0, 0, 0];
		Span<byte> amounts = [0, 0, 0, 0];
		int left = 255;
		for ( int i = 0; i < weights.Length; i++ )
		{
			joints[i] = (byte)weights[i].Joint;
			amounts[i] = (byte)Math.Min( MathF.Round( weights[i].Weight * 255 ), left );
			left -= amounts[i];
		}
		// The first is the strongest.
		amounts[0] += (byte)left;

		return new SkinnedVertex
		{
			Position = vertex.Position,
			Normal = vertex.Normal,
			Tangent = vertex.Tangent,
			TexCoord = vertex.TexCoord,
			Color = vertex.Color,
			BlendIndices = new Color32( joints[0], joints[1], joints[2], joints[3] ),
			BlendWeights = new Color32( amounts[0], amounts[1], amounts[2], amounts[3] )
		};
	}
}

/// <summary>
/// Builds a model that has no skeleton.
/// </summary>
sealed class ModelLoader( string path, ModelSkins skins, ModelProp prop ) : WeakLoader<Model>
{
	/// <summary>Hulls that are more detailed than this are simplified.</summary>
	const int MaxHullPoints = 64;

	protected override bool AlwaysKept => true;

	protected override Model Create()
	{
		List<Surface3D> surfaces;
		try
		{
			surfaces = Read( Host.Files, Host.Decls, path );
		}
		catch ( InvalidDataException ex )
		{
			Log.Warning( $"Can't load {path}: {ex.Message}" );
			return null;
		}

		var builder = Model.Builder.WithName( Path );
		var meshes = new MeshBuilder( Host, builder );
		meshes.Add( surfaces, names => skins.Find( path, names ) );
		AddCollision( builder, surfaces );
		var model = builder.Create();
		Dependencies.Keep( model, meshes.Materials );
		return model;
	}

	internal static List<Surface3D> Read( GameFiles files, Decls decls, string path )
	{
		if ( path.EndsWith( ".ase" ) )
			return Ase.Read( files.ReadText( path ) );
		return path.EndsWith( ".ma" ) ? Ma.Read( files.ReadText( path ), GeneratesNormals ) : Lwo.Read( files.Read( path ), GeneratesNormals );

		bool GeneratesNormals( string material ) => decls?.FindDeclaredMaterial( material )?.HasRenderBump == true;
	}

	void AddCollision( ModelBuilder builder, List<Surface3D> surfaces )
	{
		if ( prop?.ClipModel is { } clip && Host.Files.Has( clip ) )
		{
			try
			{
				surfaces = Read( Host.Files, Host.Decls, clip );
			}
			catch ( InvalidDataException ex )
			{
				Log.Warning( $"Can't load {clip}: {ex.Message}" );
			}
		}

		var solid = Solid( Host.Decls, surfaces );
		if ( solid.Length == 0 )
			return;

		if ( prop is not null )
		{
			var points = solid.SelectMany( x => x.Surface.Positions ).Distinct().ToArray();
			var largest = surfaces.Select( x => (x.Indices.Length, Decl: Host.Decls.FindMaterial( x.Material )) ).OrderByDescending( x => x.Length ).Select( x => x.Decl ).FirstOrDefault( x => x?.SurfaceType is not null );
			builder.AddBody( prop.Mass, Surface.FindByName( SurfaceTypes.For( largest ) ) ).AddHull( points, simplify: SimplifyOf( points.Length ) );
			return;
		}

		AddMeshBodies( builder, solid );
	}

	/// <summary>How a hull of so many points is made simpler, if it has to be.</summary>
	internal static PhysicsBodyBuilder.HullSimplify? SimplifyOf( int points ) =>
		points > MaxHullPoints ? new PhysicsBodyBuilder.HullSimplify { Method = PhysicsBodyBuilder.SimplifyMethod.IVR } : null;

	/// <summary>
	/// The surfaces of a model without a prop's hull that it collides with: those whose material isn't non-solid, and only
	/// those that are only for collisions if it has any.
	/// </summary>
	internal static (Surface3D Surface, MaterialDecl Decl)[] Solid( Decls decls, IEnumerable<Surface3D> surfaces )
	{
		var solid = surfaces.Select( x => (Surface: x, Decl: decls.FindMaterial( x.Material )) ).Where( x => x.Decl is { IsNonSolid: false } ).ToArray();
		// Models with something that's only for collisions collide with nothing else.
		if ( solid.Any( x => x.Decl.IsCollisionOnly ) )
			solid = solid.Where( x => x.Decl.IsCollisionOnly ).ToArray();
		return solid;
	}

	/// <summary>A static body of triangle meshes for each surface (<see cref="SurfaceTypes.For"/>) of what collides.</summary>
	internal static void AddMeshBodies( ModelBuilder builder, IEnumerable<(Surface3D Surface, MaterialDecl Decl)> solid )
	{
		foreach ( var group in solid.GroupBy( x => SurfaceTypes.For( x.Decl ) ) )
		{
			var body = builder.AddBody( 0, Surface.FindByName( group.Key ) );
			foreach ( var (surface, _) in group )
				body.AddMesh( surface.Positions, surface.Indices.Select( x => (uint)x ).ToArray(), default );
		}
	}
}
