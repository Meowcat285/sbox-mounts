using System.Globalization;

namespace IdTech4.Formats;

/// <summary>
/// Reads the geometry of Maya's text files, which some of Resurrection of Evil's models are.
/// </summary>
/// <remarks>
/// Only what those 41 files have. What the game makes of them was found with dhewm3, whose dmap writes the triangles of an
/// inlined model to a .proc: all 153 meshes compared, and small files made up for what theirs don't tell.
/// <list type="bullet">
/// <item>A point is moved by its tweak (<c>.pt</c>), then by every transform above it, with their pivots. Maya's y is up.
/// The order that a transform's rotations are in (<c>.ro</c>) is ignored: always x, y, z.</item>
/// <item>Normals aren't turned by the transforms, only from Maya's axes to the game's.</item>
/// <item>What's hidden (<c>.v</c>) or an intermediate object (<c>.io</c>) is there as well.</item>
/// <item>A mesh has one material, whatever its faces are connected to: the last that it's connected to.</item>
/// <item>A model with a face that isn't a triangle isn't loaded.</item>
/// </list>
/// </remarks>
public static class Ma
{
	sealed class Node
	{
		public string Parent;
		public bool IsMesh;

		public Vector3 Translation, Rotation, Scale = Vector3.One;
		public Vector3 RotatePivot, RotatePivotTranslation, ScalePivot, ScalePivotTranslation;

		/// <summary>A file's image.</summary>
		public string Image;

		public readonly List<Vector3> Points = [], Tweaks = [], Normals = [], Edges = [];
		public readonly List<Vector2> TexCoords = [];
		public readonly List<Color> Colors = [];
		public readonly List<Face> Faces = [];

		/// <summary>In the parent's space.</summary>
		public Vector3 Transform( Vector3 p )
		{
			p = (p - ScalePivot) * Scale + ScalePivot + ScalePivotTranslation - RotatePivot;
			var (sin, cos) = MathF.SinCos( Rotation.x.DegreeToRadian() );
			p = new Vector3( p.x, p.y * cos - p.z * sin, p.y * sin + p.z * cos );
			(sin, cos) = MathF.SinCos( Rotation.y.DegreeToRadian() );
			p = new Vector3( p.x * cos + p.z * sin, p.y, p.z * cos - p.x * sin );
			(sin, cos) = MathF.SinCos( Rotation.z.DegreeToRadian() );
			p = new Vector3( p.x * cos - p.y * sin, p.x * sin + p.y * cos, p.z );
			return p + RotatePivot + RotatePivotTranslation + Translation;
		}
	}

	/// <summary>A triangle. An edge that's gone along backwards is <c>-1 - edge</c>.</summary>
	sealed class Face
	{
		public int[] Edges;
		public int[] TexCoords;
		public int[] Colors;
	}

	/// <param name="text">The file.</param>
	/// <param name="generatesNormals">Whether a mesh's material, by name, has its normals worked out from its triangles (a
	/// <c>renderbump</c> material) rather than taken from the file. Null for none.</param>
	public static List<Surface3D> Read( string text, Func<string, bool> generatesNormals = null )
	{
		var nodes = new Dictionary<string, Node>();
		var meshes = new List<(string Name, Node Node)>();
		// What each input comes from. Both are "node.attribute".
		var inputs = new Dictionary<string, string>();
		// The shading engine that each mesh was connected to last.
		var shading = new Dictionary<string, string>();
		// What setAttr is about.
		Node node = null;

		var statement = new Statement( text );
		while ( statement.Next() )
		{
			if ( statement.Is( 0, "setAttr" ) )
			{
				if ( node is not null )
					ReadAttribute( statement, node );
			}
			else if ( statement.Is( 0, "createNode" ) )
			{
				node = new Node { IsMesh = statement.Is( 1, "mesh" ), Parent = statement.After( "-p" ) };
				if ( statement.After( "-n" ) is not { } name )
					continue;
				nodes[name] = node;
				if ( node.IsMesh )
					meshes.Add( (name, node) );
			}
			else if ( statement.Is( 0, "connectAttr" ) )
			{
				if ( statement.Count < 3 )
					continue;
				var (from, to) = (statement.Text( 1 ), statement.Text( 2 ));
				if ( to.EndsWith( ".dsm", StringComparison.Ordinal ) && from.IndexOf( ".iog", StringComparison.Ordinal ) is > 0 and var end )
					shading[from[..end]] = to[..^".dsm".Length];
				else
					inputs[to] = from;
			}
			else
			{
				// Attributes set after something else is selected are that's.
				node = null;
			}
		}

		var builder = new SurfaceBuilder();
		foreach ( var (name, mesh) in meshes )
		{
			if ( mesh.Faces.Count == 0 )
				continue;
			// The game's own for what has none.
			var material = "_default";
			if ( shading.TryGetValue( name, out var group ) && NodeInto( $"{group}.ss" ) is { } shader && NodeInto( $"{shader}.c" ) is { } file && nodes.TryGetValue( file, out var image ) && image.Image is not null )
				material = DeclName.Normalize( ToMaterial( image.Image ) );
			AddMesh( builder, mesh, Points( mesh, nodes ), material, mesh.Normals.Count == 0 || generatesNormals?.Invoke( material ) == true );
		}
		return builder.Build();

		string NodeInto( string input ) => inputs.TryGetValue( input, out var from ) ? from.Split( '.' )[0] : null;
	}

	static void ReadAttribute( Statement statement, Node node )
	{
		// Flags and their values come first (-s 4), and the type after the name.
		int at = 1;
		while ( at < statement.Count && statement.Span( at ) is not ['.', ..] )
			at++;
		if ( at >= statement.Count )
			return;
		var name = statement.Span( at++ );
		if ( statement.Is( at, "-type" ) )
			at += 2;

		// Elements are set in parts: .vt[0:165], then .vt[166:331].
		int first = 0;
		int bracket = name.LastIndexOf( '[' );
		if ( bracket > 0 && name[^1] == ']' )
		{
			var range = name[(bracket + 1)..^1];
			int colon = range.IndexOf( ':' );
			if ( !int.TryParse( colon >= 0 ? range[..colon] : range, NumberStyles.None, CultureInfo.InvariantCulture, out first ) )
				return;
			name = name[..bracket];
		}

		switch ( name )
		{
			case ".t": node.Translation = statement.Vector( at ); break;
			case ".r": node.Rotation = statement.Vector( at ); break;
			case ".s": node.Scale = statement.Vector( at ); break;
			case ".rp": node.RotatePivot = statement.Vector( at ); break;
			case ".rpt": node.RotatePivotTranslation = statement.Vector( at ); break;
			case ".sp": node.ScalePivot = statement.Vector( at ); break;
			case ".spt": node.ScalePivotTranslation = statement.Vector( at ); break;
			// Long paths are split up, with parentheses around the parts.
			case ".ftn": node.Image = string.Concat( Enumerable.Range( at, statement.Count - at ).Select( statement.Text ).Where( x => x is not ("(" or ")" or "+") ) ); break;
			case ".vt" when node.IsMesh: Fill( node.Points, 3, statement.Vector ); break;
			case ".pt" when node.IsMesh: Fill( node.Tweaks, 3, statement.Vector ); break;
			case ".n" when node.IsMesh: Fill( node.Normals, 3, statement.Vector ); break;
			case ".ed" when node.IsMesh: Fill( node.Edges, 3, statement.Vector ); break;
			case ".uvst[0].uvsp" when node.IsMesh: Fill( node.TexCoords, 2, x => new Vector2( statement.Float( x ), statement.Float( x + 1 ) ) ); break;
			case ".clr" when node.IsMesh: Fill( node.Colors, 4, x => new Color( statement.Float( x ), statement.Float( x + 1 ), statement.Float( x + 2 ), statement.Float( x + 3 ) ) ); break;
			case ".fc" when node.IsMesh: ReadFaces( statement, at, node.Faces ); break;
		}

		void Fill<T>( List<T> list, int size, Func<int, T> read )
		{
			int count = (statement.Count - at) / size;
			// Every element is somewhere in the file, so there can't be more than it has characters.
			if ( first > statement.Length )
				throw new InvalidDataException( $"There can't be an element {first}" );
			while ( list.Count < first + count )
				list.Add( default );
			for ( int i = 0; i < count; i++ )
				list[first + i] = read( at + i * size );
		}
	}

	/// <summary>Faces are in order, however many parts they're in: <c>f 3 0 1 2 mu 0 3 0 1 2 fc 3 0 1 2</c>.</summary>
	static void ReadFaces( Statement statement, int at, List<Face> faces )
	{
		while ( at < statement.Count )
		{
			if ( statement.Is( at, "f" ) )
			{
				faces.Add( new Face { Edges = Numbers( at + 1 ) } );
				if ( faces[^1].Edges.Length != 3 )
					throw new InvalidDataException( "Face is not a triangle" );
			}
			else if ( faces.Count > 0 && statement.Is( at, "mu" ) )
			{
				// After the number of a set of texture coordinates, of which only the first is used.
				bool isFirst = statement.Is( at + 1, "0" );
				var numbers = Numbers( at + 2 );
				if ( isFirst )
					faces[^1].TexCoords = numbers;
			}
			else if ( faces.Count > 0 && statement.Is( at, "fc" ) )
			{
				faces[^1].Colors = Numbers( at + 1 );
			}
			else
			{
				throw new InvalidDataException( $"Unexpected {statement.Text( at )} in faces" );
			}
		}

		int[] Numbers( int start )
		{
			int count = statement.Int( start );
			if ( count < 0 || count > statement.Count - start - 1 )
				throw new InvalidDataException( "A face is truncated" );
			at = start + 1 + count;
			var numbers = new int[count];
			for ( int i = 0; i < count; i++ )
				numbers[i] = statement.Int( start + 1 + i );
			return numbers;
		}
	}

	/// <summary>A mesh's points where the game has them.</summary>
	static Vector3[] Points( Node mesh, Dictionary<string, Node> nodes )
	{
		var points = mesh.Points.Select( ( x, i ) => i < mesh.Tweaks.Count ? x + mesh.Tweaks[i] : x ).ToArray();
		// Nothing has more above it than there are nodes, unless they go around.
		int depth = 0;
		for ( var parent = mesh.Parent; parent is not null && nodes.TryGetValue( parent, out var node ) && depth < nodes.Count; parent = node.Parent, depth++ )
			for ( int i = 0; i < points.Length; i++ )
				points[i] = node.Transform( points[i] );
		for ( int i = 0; i < points.Length; i++ )
			points[i] = ToGame( points[i] );
		return points;
	}

	static Vector3 ToGame( Vector3 v ) => new( v.x, -v.z, v.y );

	static void AddMesh( SurfaceBuilder builder, Node mesh, Vector3[] points, string material, bool generates )
	{
		var texCoords = mesh.TexCoords.Select( x => new Vector2( x.x, 1 - x.y ) ).ToArray();
		var welded = ModelVertices.Weld( points.Length, i => points[i], ModelVertices.PositionSlop );
		var texCoordWelds = ModelVertices.Weld( texCoords.Length, i => new Vector3( texCoords[i], 0 ), ModelVertices.TexCoordSlop );
		var colors = mesh.Colors.Select( x => x.ToColor32() ).ToArray();
		bool hasColors = colors.Length > 0 && mesh.Faces.Any( x => x.Colors is not null );

		// The normal that each point had last, by number.
		var lastNormals = new int[points.Length];
		Array.Fill( lastNormals, -1 );
		int normalCount = 0;
		var lastColor = Color32.White;

		var polygons = new List<ModelVertices.Polygon>( mesh.Faces.Count );
		var corners = new ModelVertices.Corner[3];
		foreach ( var face in mesh.Faces )
		{
			// Normals are numbered in the order of the corners. One beside a soft edge has its point's last if there's one.
			for ( int c = 0; c < 3; c++ )
			{
				var (point, isSoft) = Edge( face.Edges[c] );
				isSoft |= Edge( face.Edges[(c + 2) % 3] ).IsSoft;
				if ( !isSoft || lastNormals[point] < 0 )
					lastNormals[point] = normalCount++;
				int normal = lastNormals[point];
				var texCoord = face.TexCoords is { } numbers && c < numbers.Length ? texCoords[texCoordWelds[Checked( numbers[c], texCoords.Length )]] : default;
				corners[c] = new ModelVertices.Corner( welded[point], texCoord, Color32.White, normal < mesh.Normals.Count ? ToGame( mesh.Normals[normal] ).Normal : default );
			}

			// The game goes through the corners as 0, 2, 1, and one without a colour has that of the one before.
			for ( int c = 0; c < 3 && hasColors; c++ )
			{
				int corner = (3 - c) % 3;
				if ( face.Colors is { } numbers && corner < numbers.Length && numbers[corner] >= 0 )
					lastColor = colors[Checked( numbers[corner], colors.Length )];
				corners[corner] = corners[corner] with { Color = lastColor };
			}

			var plane = Vector3.Cross( points[corners[1].Point] - points[corners[0].Point], points[corners[2].Point] - points[corners[0].Point] ).Normal;
			// Ending with the corner that the game begins with.
			polygons.Add( new ModelVertices.Polygon( [corners[1], corners[2], corners[0]], plane ) );
		}
		ModelVertices.Add( builder, material, points, polygons, generates, hasColors );

		(int Point, bool IsSoft) Edge( int number )
		{
			var edge = mesh.Edges[Checked( number < 0 ? -1 - number : number, mesh.Edges.Count )];
			return (Checked( (int)(number < 0 ? edge.y : edge.x), points.Length ), edge.z != 0);
		}

		static int Checked( int index, int count ) => (uint)index < (uint)count ? index : throw new InvalidDataException( $"There's no element {index}, only {count}" );
	}

	/// <summary>
	/// Images have the path that they had on an artist's machine: a material's name is what follows the first folder called
	/// <c>base</c>, or the first called <c>d3xp</c> if there's none, both in lower case only (Doom3.exe 0x4424c0). It's
	/// empty if there's neither.
	/// </summary>
	/// <remarks>
	/// So <c>Z:/D3XP/d3xp/textures/x.tga</c> is textures/x, but <c>D:/d3xp/d3xp/textures/x.tga</c> is d3xp/textures/x, which
	/// the game doesn't have either.
	/// </remarks>
	static string ToMaterial( string path )
	{
		path = path.Replace( '\\', '/' );
		foreach ( var folder in new[] { "/base/", "/d3xp/" } )
			if ( path.IndexOf( folder, StringComparison.Ordinal ) is >= 0 and var at )
				return path[(at + folder.Length)..];
		return "";
	}

	/// <summary>
	/// The words of one statement at a time, each of which ends with a semicolon. Files have hundreds of thousands of numbers,
	/// so the words are only looked at in place.
	/// </summary>
	sealed class Statement( string text )
	{
		readonly List<(int Start, int Length)> words = [];
		int position;

		public int Count => words.Count;

		/// <summary>The whole file's.</summary>
		public int Length => text.Length;

		public ReadOnlySpan<char> Span( int index ) => index < words.Count ? text.AsSpan( words[index].Start, words[index].Length ) : default;

		public string Text( int index ) => Span( index ).ToString();

		public bool Is( int index, string word ) => Span( index ).SequenceEqual( word );

		/// <summary>What follows a flag, or null.</summary>
		public string After( string flag )
		{
			for ( int i = 0; i + 1 < words.Count; i++ )
				if ( Is( i, flag ) )
					return Text( i + 1 );
			return null;
		}

		public float Float( int index ) => float.TryParse( Span( index ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) && float.IsFinite( value ) ? value : 0;

		public int Int( int index ) => int.TryParse( Span( index ), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value )
			? value : throw new InvalidDataException( $"Expected a whole number but found {Text( index )}" );

		public Vector3 Vector( int index ) => new( Float( index ), Float( index + 1 ), Float( index + 2 ) );

		/// <summary>Goes to the next statement, unless there's none.</summary>
		public bool Next()
		{
			words.Clear();
			while ( position < text.Length )
			{
				char c = text[position];
				if ( c <= ' ' )
				{
					position++;
				}
				else if ( c == ';' )
				{
					position++;
					if ( words.Count > 0 )
						return true;
				}
				else if ( c == '/' && position + 1 < text.Length && text[position + 1] == '/' )
				{
					while ( position < text.Length && text[position] != '\n' )
						position++;
				}
				else if ( c == '"' )
				{
					int end = text.IndexOf( '"', position + 1 );
					if ( end < 0 )
						end = text.Length;
					words.Add( (position + 1, end - position - 1) );
					position = end + 1;
				}
				else
				{
					int start = position;
					while ( position < text.Length && text[position] > ' ' && text[position] is not (';' or '"') )
						position++;
					words.Add( (start, position - start) );
				}
			}
			return words.Count > 0;
		}
	}
}
