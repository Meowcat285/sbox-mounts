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

	// Operations come first.
	const int ConstantCode = 13, TimeCode = 14, LookupCode = 15;

	readonly List<Vector4> instructions = [];
	readonly Dictionary<Expression, int> registers = [];
	readonly List<Table> tables = [];
	readonly List<(float Value, int Source)> values = [];

	public int InstructionCount => instructions.Count;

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

	public Texture Build()
	{
		int width = Math.Max( MinWidth, Math.Max( instructions.Count, tables.Select( x => x.Values.Length ).DefaultIfEmpty().Max() ) );
		int height = FirstTableRow + tables.Count;
		var texels = new float[width * height * 4];
		void Put( int row, int index, float value ) => texels[row * width * 4 + index] = value;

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

		var data = new byte[texels.Length * sizeof( float )];
		Buffer.BlockCopy( texels, 0, data, 0, data.Length );
		return Texture.Create( width, height, ImageFormat.RGBA32323232F ).WithStaticUsage().WithData( data ).Finish();
	}
}
