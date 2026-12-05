namespace IdTech4.Scripting;

/// <summary>
/// Writes down what scripts print and which events they call, with their arguments and results, as lines of text, for
/// test tools to compare with the game's traces (<c>doom3-script-trace</c>, <c>doom3-script-probe</c>). Set it as a
/// runtime's <see cref="ScriptRuntime.Tracer"/>.
/// </summary>
public sealed class ScriptRecorder : IScriptTracer
{
	/// <summary>The events to write down; empty for every one.</summary>
	public HashSet<string> Events { get; } = new( StringComparer.Ordinal );

	/// <summary>The most lines kept; the oldest go first.</summary>
	public int Limit { get; set; } = 100_000;

	/// <summary>What was written down: "frame thread text" for prints, "frame thread target.event(arguments) = result" for events.</summary>
	public List<string> Lines { get; } = [];

	public void Printed( ScriptThread thread, string text, bool newline ) => Add( thread, $"print {text}" );

	public void EventCalled( ScriptThread thread, ScriptEntity target, ScriptEvent e, ReadOnlySpan<ScriptValue> arguments, ScriptValue result, bool handled )
	{
		if ( Events.Count > 0 && !Events.Contains( e.Name ) )
			return;
		var text = new System.Text.StringBuilder();
		text.Append( target?.Name ?? "sys" ).Append( '.' ).Append( e.Name ).Append( '(' );
		for ( int i = 0; i < arguments.Length; i++ )
		{
			if ( i > 0 )
				text.Append( ", " );
			text.Append( Describe( arguments[i], i < e.Parameters.Length ? e.Parameters[i] : null ) );
		}
		text.Append( ')' );
		if ( e.ReturnType != ScriptType.Void )
			text.Append( " = " ).Append( Describe( result, e.ReturnType ) );
		if ( !handled )
			text.Append( " (unanswered)" );
		Add( thread, text.ToString() );
	}

	static string Describe( ScriptValue value, ScriptType type )
	{
		if ( type is null )
			return value.Ref is string s ? $"\"{s}\"" : value.Ref is ScriptEntity entity ? $"${entity.Name}" : ScriptValue.FormatFloat( value.X );
		return type.Kind switch
		{
			ScriptTypeKind.String => $"\"{value.String}\"",
			ScriptTypeKind.Vector => $"'{ScriptValue.FormatVector( value.X, value.Y, value.Z )}'",
			ScriptTypeKind.Entity or ScriptTypeKind.Object => value.Entity is { } entity ? $"${entity.Name}" : "null",
			_ => ScriptValue.FormatFloat( value.X ),
		};
	}

	void Add( ScriptThread thread, string text )
	{
		if ( Lines.Count >= Limit )
			Lines.RemoveAt( 0 );
		Lines.Add( $"{thread?.Runtime?.Frame ?? 0} {thread?.Name} {text}" );
	}
}
