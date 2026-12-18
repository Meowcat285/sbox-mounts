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

	/// <summary>The most lines kept in Lines and in Json; the oldest go first.</summary>
	public int Limit { get; set; } = 100_000;

	/// <summary>What was written down: "frame thread text" for prints, "frame thread target.event(arguments) = result" for events.</summary>
	public List<string> Lines { get; } = [];

	/// <summary>
	/// The same calls, prints and thread starts and ends as JSON lines in the <c>doom3-script-trace</c> skill's
	/// timeline schema (types <c>script_event</c>, <c>thread_start</c>, <c>thread_end</c>, <c>print</c>), for its
	/// diff tool. Tics count from <see cref="StartFrame"/>; the runtime's frames are the game's tics. Only kept when
	/// <see cref="WriteJson"/> is on.
	/// </summary>
	public List<string> Json { get; } = [];

	public bool WriteJson { get; set; }

	/// <summary>The runtime frame that is tic 0.</summary>
	public long StartFrame { get; set; }

	void AddJson( ScriptThread thread, string type, string rest )
	{
		if ( !WriteJson )
			return;
		KeepRoom( Json );
		long tic = (thread?.Runtime?.Frame ?? StartFrame) - StartFrame;
		Json.Add( $"{{\"tic\":{tic},\"ms\":{(long)Math.Floor( tic * 1000.0 / 60 )},\"type\":\"{type}\",\"thread\":{thread?.Number ?? 0},\"thread_name\":{Quote( thread?.Name )}{rest}}}" );
	}

	static string Quote( string s ) => s is null ? "null" : "\"" + s.Replace( "\\", "\\\\" ).Replace( "\"", "\\\"" ).Replace( "\n", "\\n" ) + "\"";

	static string Json1( ScriptValue value, ScriptType type )
	{
		static string F( float f ) => float.IsFinite( f ) ? f.ToString( "R", System.Globalization.CultureInfo.InvariantCulture ) : "0";
		if ( type is null )
			return value.Ref is string s ? Quote( s ) : value.Ref is ScriptEntity en ? Quote( "$" + en.Name ) : F( value.X );
		return type.Kind switch
		{
			ScriptTypeKind.String => Quote( value.String ),
			ScriptTypeKind.Vector => $"[{F( value.X )},{F( value.Y )},{F( value.Z )}]",
			ScriptTypeKind.Entity or ScriptTypeKind.Object => value.Entity is { } entity ? Quote( "$" + entity.Name ) : "null",
			_ => F( value.X ),
		};
	}

	public void ThreadStarted( ScriptThread thread, ScriptFunction function, ScriptThread by ) =>
		AddJson( thread, "thread_start", $",\"func\":{Quote( function?.Name )},\"cause\":{(by is not null ? $"{{\"by\":\"thread\",\"thread_name\":{Quote( by.Name )},\"func\":{Quote( by.Function?.Name )}}}" : Quote( thread?.Cause ))}" );

	public void ThreadEnded( ScriptThread thread, bool killed ) => AddJson( thread, "thread_end", $",\"how\":\"{(killed ? "killed" : "done")}\"" );

	public void Printed( ScriptThread thread, string text, bool newline )
	{
		Add( thread, $"print {text}" );
		AddJson( thread, "print", $",\"text\":{Quote( text )},\"newline\":{(newline ? "true" : "false")}" );
	}

	public void EventCalled( ScriptThread thread, ScriptEntity target, ScriptEvent e, ReadOnlySpan<ScriptValue> arguments, ScriptValue result, bool handled )
	{
		if ( Events.Count > 0 && !Events.Contains( e.Name ) )
			return;
		if ( WriteJson )
		{
			var args = new System.Text.StringBuilder();
			for ( int i = 0; i < arguments.Length; i++ )
				args.Append( i > 0 ? "," : "" ).Append( Json1( arguments[i], i < e.Parameters.Length ? e.Parameters[i] : null ) );
			string ret = e.ReturnType != ScriptType.Void ? Json1( result, e.ReturnType ) : "null";
			AddJson( thread, "script_event", $",\"func\":{Quote( thread?.Function?.Name )},\"file\":{Quote( thread?.Function?.File )},\"line\":{thread?.Line ?? 0},\"self\":{(thread?.Self is { } self ? Quote( "$" + self.Name ) : "null")},\"target\":{(target is null ? "\"sys\"" : Quote( target.Name ))},\"event\":{Quote( e.Name )},\"args\":[{args}],\"ret\":{ret}{(handled ? "" : ",\"no_target\":true")}" );
		}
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
		KeepRoom( Lines );
		Lines.Add( $"{thread?.Runtime?.Frame ?? 0} {thread?.Name} {text}" );
	}

	/// <summary>
	/// Makes room for a line when a list is at <see cref="Limit"/>: the oldest tenth goes at once, so Lines and Json both
	/// keep the latest lines, without moving the whole list for every line as removing one at a time would.
	/// </summary>
	void KeepRoom( List<string> list )
	{
		if ( list.Count >= Limit )
			list.RemoveRange( 0, Math.Max( 1, Math.Min( list.Count, Limit / 10 ) ) );
	}
}
