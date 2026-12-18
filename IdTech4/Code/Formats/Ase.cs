namespace IdTech4.Formats;

/// <summary>
/// Reads the geometry of 3D Studio Max's text exports.
/// </summary>
public static class Ase
{
	sealed class MaterialInfo
	{
		public string Name;
		public Vector2 Offset;
		public Vector2 Tiling = Vector2.One;
		public float Angle;

		public Vector2 Apply( Vector2 uv )
		{
			float sin = MathF.Sin( Angle ), cos = MathF.Cos( Angle );
			uv = new Vector2( uv.x * Tiling.x + Offset.x, uv.y * Tiling.y + Offset.y );
			return new Vector2( uv.x * cos + uv.y * sin, uv.y * cos - uv.x * sin );
		}
	}

	sealed class Mesh
	{
		public int Material = -1;
		public readonly Vector3[] Rows = [Vector3.Forward, Vector3.Left, Vector3.Up];
		public readonly Dictionary<int, Vector3> Positions = [];
		public readonly Dictionary<int, Vector2> TexCoords = [];
		public readonly Dictionary<int, Color32> Colors = [];
		public readonly Dictionary<int, int[]> Faces = [];
		public readonly Dictionary<int, int[]> TexCoordFaces = [];
		public readonly Dictionary<int, int[]> ColorFaces = [];
		public readonly Dictionary<int, List<Vector3>> Normals = [];
	}

	public static List<Surface3D> Read( string text )
	{
		var materials = new Dictionary<int, MaterialInfo>();
		var meshes = new List<Mesh>();
		MaterialInfo material = null;
		Mesh mesh = null;
		int face = -1;
		// The names of the blocks that a line is in.
		var blocks = new Stack<string>();

		foreach ( var line in text.Split( '\n' ) )
		{
			var words = Split( line );
			if ( words.Count == 0 )
				continue;
			if ( words[0] == "}" )
			{
				if ( blocks.Count > 0 ) blocks.Pop();
				continue;
			}
			bool opens = words[^1] == "{";

			switch ( words[0] )
			{
				case "*MATERIAL" when blocks.Count > 0 && blocks.Peek() == "*MATERIAL_LIST":
					materials[Int( 1 )] = material = new MaterialInfo();
					break;
				case "*BITMAP" when material is not null && blocks.Contains( "*MAP_DIFFUSE" ):
					material.Name = ToMaterial( words[1] );
					break;
				case "*UVW_U_OFFSET" when material is not null: material.Offset.x = Float( 1 ); break;
				case "*UVW_V_OFFSET" when material is not null: material.Offset.y = Float( 1 ); break;
				case "*UVW_U_TILING" when material is not null: material.Tiling.x = Float( 1 ); break;
				case "*UVW_V_TILING" when material is not null: material.Tiling.y = Float( 1 ); break;
				case "*UVW_ANGLE" when material is not null: material.Angle = Float( 1 ); break;
				case "*GEOMOBJECT":
					meshes.Add( mesh = new Mesh() );
					material = null;
					break;
				case "*MATERIAL_REF" when mesh is not null: mesh.Material = Int( 1 ); break;
				case "*TM_ROW0" when mesh is not null: mesh.Rows[0] = Vector( 1 ); break;
				case "*TM_ROW1" when mesh is not null: mesh.Rows[1] = Vector( 1 ); break;
				case "*TM_ROW2" when mesh is not null: mesh.Rows[2] = Vector( 1 ); break;
				case "*MESH_VERTEX" when mesh is not null: mesh.Positions[Int( 1 )] = Vector( 2 ); break;
				case "*MESH_TVERT" when mesh is not null: mesh.TexCoords[Int( 1 )] = new Vector2( Float( 2 ), Float( 3 ) ); break;
				case "*MESH_VERTCOL" when mesh is not null: mesh.Colors[Int( 1 )] = new Color( Float( 2 ), Float( 3 ), Float( 4 ) ).ToColor32(); break;
				case "*MESH_TFACE" when mesh is not null: mesh.TexCoordFaces[Int( 1 )] = [Int( 2 ), Int( 3 ), Int( 4 )]; break;
				case "*MESH_CFACE" when mesh is not null: mesh.ColorFaces[Int( 1 )] = [Int( 2 ), Int( 3 ), Int( 4 )]; break;
				case "*MESH_FACE" when mesh is not null:
				{
					// The numbers come after their names.
					int After( string name ) => int.Parse( words[words.IndexOf( name ) + 1] );
					mesh.Faces[int.Parse( words[1].TrimEnd( ':' ) )] = [After( "A:" ), After( "B:" ), After( "C:" )];
					break;
				}
				case "*MESH_FACENORMAL" when mesh is not null:
					face = Int( 1 );
					mesh.Normals[face] = [];
					break;
				case "*MESH_VERTEXNORMAL" when mesh is not null && face >= 0 && mesh.Normals.TryGetValue( face, out var normals ):
				{
					var normal = Vector( 2 );
					normals.Add( (mesh.Rows[0] * normal.x + mesh.Rows[1] * normal.y + mesh.Rows[2] * normal.z).Normal );
					break;
				}
			}

			if ( opens )
				blocks.Push( words[0] );

			int Int( int index ) => int.Parse( words[index].TrimEnd( ':' ) );
			float Float( int index ) => Lexer.TryParse( words[index], out float value ) ? value : 0;
			Vector3 Vector( int index ) => new( Float( index ), Float( index + 1 ), Float( index + 2 ) );
		}

		var builder = new SurfaceBuilder();
		foreach ( var part in meshes )
		{
			if ( !materials.TryGetValue( part.Material, out var info ) || info.Name is null )
				continue;

			foreach ( var (index, points) in part.Faces )
			{
				if ( points.Any( x => !part.Positions.ContainsKey( x ) ) )
					continue;
				var corners = new SurfaceBuilder.Corner[3];
				// A file without normals (cone.ASE, toilet.ase: 22 of the game's 168) leaves them to be worked out from the
				// triangles, smoothed in each place (Surface3D.BuildFrames): the game draws those models smooth, where each
				// triangle's own normal draws them faceted (package F2, pairs 0006, 0018, 0019).
				var normals = part.Normals.GetValueOrDefault( index );
				for ( int i = 0; i < 3; i++ )
				{
					var uv = part.TexCoordFaces.TryGetValue( index, out var uvs ) ? part.TexCoords.GetValueOrDefault( uvs[i] ) : default;
					var color = part.ColorFaces.TryGetValue( index, out var colors ) && part.Colors.TryGetValue( colors[i], out var found ) ? found : Color32.White;
					uv = info.Apply( uv );
					corners[i] = new SurfaceBuilder.Corner( part.Positions[points[i]], normals is { Count: 3 } ? normals[i] : Vector3.Zero, new Vector2( uv.x, 1 - uv.y ), color );
				}
				builder.Add( info.Name, corners[0], corners[1], corners[2], part.Colors.Count > 0 );
			}
		}
		return builder.Build();
	}

	static readonly string[] GameRoots = ["base/", "d3xp/"];

	/// <summary>
	/// Images have the path that they had on an artist's machine: what follows the first game folder in it, and any game
	/// folders right after that.
	/// </summary>
	/// <remarks>
	/// dhewm3 -game d3xp light dumps (play-test fixes round 1, playtest1 dh\grab_out, dh\ase_out) named these materials:
	/// <c>\\cortex\nerveworx\D3XP\d3xp\models\weapons\grabber\grabber_world.tga</c> as models/weapons/grabber/grabber_world
	/// (the first match alone gives d3xp/models/..., a material that isn't there, and the grabber's world model comes out
	/// empty), <c>Z:\D3XP\base\textures\caves\sbricks1.tga</c> as textures/caves/sbricks1, and
	/// <c>W:\doom\base\models\mapobjects\base\chairs\chair3.tga</c> as models/mapobjects/base/chairs/chair3 (not the last
	/// match). Of the 313 paths in the games' ASE files, 27 have a game folder more than once.
	/// </remarks>
	static string ToMaterial( string path )
	{
		path = GameFiles.Normalize( path );
		int first = -1;
		foreach ( var root in GameRoots )
		{
			int at = path.IndexOf( "/" + root, StringComparison.Ordinal );
			if ( at >= 0 && (first < 0 || at < first) )
				first = at;
		}
		if ( first < 0 )
			return DeclName.Normalize( path );
		path = path[(first + 1)..];
		for ( bool more = true; more; )
		{
			more = false;
			foreach ( var root in GameRoots )
				if ( path.StartsWith( root, StringComparison.Ordinal ) )
				{
					path = path[root.Length..];
					more = true;
				}
		}
		return DeclName.Normalize( path );
	}

	static List<string> Split( string line )
	{
		var words = new List<string>();
		for ( int i = 0; i < line.Length; )
		{
			if ( line[i] <= ' ' )
			{
				i++;
				continue;
			}
			int start = i;
			if ( line[i] == '"' )
			{
				int end = line.IndexOf( '"', i + 1 );
				if ( end < 0 ) end = line.Length;
				words.Add( line[(start + 1)..end] );
				i = end + 1;
				continue;
			}
			while ( i < line.Length && line[i] > ' ' ) i++;
			words.Add( line[start..i] );
		}
		return words;
	}
}
