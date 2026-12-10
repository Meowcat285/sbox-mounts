using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Puts a material's numbers into a texture, along with instructions that work out those that change. The shader has the
/// other end of this.
/// </summary>
sealed class StageProgram
{
	const int MaxInstructions = 128;
	const int MinWidth = 64;
	const int ValueRow = 0, SourceRow = 1, InstructionRow = 2, FirstTableRow = 3;

	// Operations come first. Lookups take 15 to 18 (with their flags); a parm of what's drawn reads the renderer's
	// Doom3Parms attributes (see LiveMaterial).
	const int ConstantCode = 13, TimeCode = 14, LookupCode = 15, ParmCode = 19;

	readonly List<Vector4> instructions = [];
	readonly Dictionary<Expression, int> registers = [];
	readonly List<Table> tables = [];
	readonly List<(float Value, int Source)> values = [];

	public int InstructionCount => instructions.Count;

	/// <summary>
	/// The global parms the program is written with: each <c>globalN</c> is an instruction holding its value, so that new
	/// values only change numbers (see <c>IdTech4Mount.ApplyGlobals</c>). Null for 0, as when a map starts.
	/// </summary>
	public IReadOnlyList<float> Globals { get; init; }

	/// <summary>Make room up to a number of values.</summary>
	public void PadTo( int count )
	{
		while ( values.Count < count )
			values.Add( (0, -1) );
	}

	public void Add( params IEnumerable<Expression> expressions )
	{
		foreach ( var expression in expressions )
		{
			int source = -1;
			// What's too much to work out stays as it is at first.
			if ( !expression.IsConstant && instructions.Count + CountOf( expression ) <= MaxInstructions )
				source = Compile( expression );
			values.Add( (expression.Initial, source) );
		}
	}

	static int CountOf( Expression expression ) => expression switch
	{
		Expression.Binary x => 1 + CountOf( x.A ) + CountOf( x.B ),
		Expression.Lookup x => 1 + CountOf( x.Index ),
		_ => 1
	};

	int Compile( Expression expression )
	{
		if ( registers.TryGetValue( expression, out int found ) )
			return found;

		var instruction = expression switch
		{
			Expression.Constant x => new Vector4( ConstantCode, x.Value, 0, 0 ),
			Expression.Time => new Vector4( TimeCode, 0, 0, 0 ),
			// The mount plays no sound into materials: it's heard as silence.
			Expression.Sound => new Vector4( ConstantCode, 0, 0, 0 ),
			Expression.Global x => new Vector4( ConstantCode, Globals is not null && x.Index < Globals.Count ? Globals[x.Index] : 0, 0, 0 ),
			// Only a live material's program still has parms (every other material is built with its parms bound in)
			Expression.Parm x => new Vector4( ParmCode, x.Index, 0, 0 ),
			Expression.Binary x => new Vector4( (int)x.Operation, Compile( x.A ), Compile( x.B ), 0 ),
			Expression.Lookup x => Lookup( x ),
			_ => throw new InvalidOperationException()
		};
		instructions.Add( instruction );
		return registers[expression] = instructions.Count - 1;
	}

	Vector4 Lookup( Expression.Lookup lookup )
	{
		int index = Compile( lookup.Index );
		int table = tables.IndexOf( lookup.Table );
		if ( table < 0 )
		{
			table = tables.Count;
			tables.Add( lookup.Table );
		}
		int flags = (lookup.Table.IsClamped ? 1 : 0) | (lookup.Table.IsSnapped ? 2 : 0);
		return new Vector4( LookupCode + flags, index, FirstTableRow + table, lookup.Table.Values.Length );
	}

	/// <summary>
	/// The texture. One that's <paramref name="dynamic"/> can have its texels written again (see
	/// <see cref="Texels"/>), for a material whose numbers change at run time.
	/// </summary>
	public Texture Build( bool dynamic = false )
	{
		var texels = Texels( out int width, out int height );
		var data = new byte[texels.Length * sizeof( float )];
		Buffer.BlockCopy( texels, 0, data, 0, data.Length );
		var builder = Texture.Create( width, height, ImageFormat.RGBA32323232F );
		return (dynamic ? builder : builder.WithStaticUsage()).WithData( data ).Finish();
	}

	/// <summary>What <see cref="Build"/> puts in the texture, RGBA by RGBA, and how big it is.</summary>
	public float[] Texels( out int width, out int height )
	{
		width = Math.Max( MinWidth, Math.Max( instructions.Count, tables.Select( x => x.Values.Length ).DefaultIfEmpty().Max() ) );
		height = FirstTableRow + tables.Count;
		var texels = new float[width * height * 4];
		int rowWidth = width;
		void Put( int row, int index, float value ) => texels[row * rowWidth * 4 + index] = value;

		for ( int i = 0; i < values.Count; i++ )
		{
			Put( ValueRow, i, values[i].Value );
			Put( SourceRow, i, values[i].Source );
		}
		for ( int i = 0; i < instructions.Count; i++ )
		{
			for ( int c = 0; c < 4; c++ )
				Put( InstructionRow, i * 4 + c, instructions[i][c] );
		}
		for ( int table = 0; table < tables.Count; table++ )
		{
			for ( int i = 0; i < tables[table].Values.Length; i++ )
				Put( FirstTableRow + table, i * 4, tables[table].Values[i] );
		}
		return texels;
	}
}
