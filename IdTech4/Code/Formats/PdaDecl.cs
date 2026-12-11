using System.Text;

namespace IdTech4.Formats;

/// <summary>
/// A <c>pda</c> decl (<c>newpdas/*.pda</c>): someone's PDA, which picking it up adds to the player's PDA screen. Its fields
/// are those Doom3.exe's PDA decl parser reads (0x00437d0e on: name, fullname, icon, id, post, title, security) and the
/// lists of what's on it.
/// </summary>
public sealed record PdaDecl
{
	public required string Name { get; init; }

	/// <summary>What the PDA list shows (<c>name</c>), the owner's full name, picture, id, post, title and security clearance.</summary>
	public string Title { get; init; } = "";
	public string FullName { get; init; } = "";
	public string Icon { get; init; } = "";
	public string Id { get; init; } = "";
	public string Post { get; init; } = "";
	public string Rank { get; init; } = "";
	public string Security { get; init; } = "";

	/// <summary><c>pda_email</c>, <c>pda_audio</c> and <c>pda_video</c>, in order: decl names.</summary>
	public IReadOnlyList<string> Emails { get; init; } = [];
	public IReadOnlyList<string> Audios { get; init; } = [];
	public IReadOnlyList<string> Videos { get; init; } = [];
}

/// <summary>An <c>email</c> decl (Doom3.exe 0x004370e1: text, subject, date, to, from).</summary>
public sealed record EmailDecl( string Name, string From, string To, string Subject, string Date, string Text );

/// <summary>An <c>audio</c> decl, an audio log: its title, sound shader, notes and picture.</summary>
public sealed record AudioDecl( string Name, string Title, string Sound, string Info, string Preview );

/// <summary>A <c>video</c> decl, a video disk: its title, the video (a RoQ path), its sound shader, notes and picture.</summary>
public sealed record VideoDecl( string Name, string Title, string Video, string Sound, string Info, string Preview );

/// <summary>Reads the PDA decls (<c>pda</c>, <c>email</c>, <c>audio</c>, <c>video</c>) of a <c>.pda</c> file's bodies.</summary>
public static class PdaDecls
{
	/// <summary>
	/// A quoted string as the game's lexer gives it: <c>\n</c>, <c>\t</c>, <c>\"</c> and <c>\\</c> turned into what they
	/// stand for (the emails' text is written with them).
	/// </summary>
	static string Unescape( string text )
	{
		if ( text.IndexOf( '\\' ) < 0 )
			return text;
		var built = new StringBuilder( text.Length );
		for ( int i = 0; i < text.Length; i++ )
		{
			char c = text[i];
			if ( c == '\\' && i + 1 < text.Length )
			{
				char next = text[++i];
				built.Append( next switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => next } );
			}
			else
				built.Append( c );
		}
		return built.ToString();
	}

	/// <summary>The key-value pairs of a body (after its opening brace), with a block value's strings joined (an email's <c>text { … }</c>).</summary>
	static List<(string Key, string Value)> Pairs( Lexer lexer )
	{
		lexer.Expect( "{" );
		var pairs = new List<(string, string)>();
		while ( !lexer.AtEnd && !lexer.Peek.Is( "}" ) )
		{
			var key = lexer.Next().Text.ToLowerInvariant();
			if ( lexer.TryTake( "{" ) )
			{
				var joined = new StringBuilder();
				while ( !lexer.AtEnd && !lexer.Peek.Is( "}" ) )
					joined.Append( Unescape( lexer.Next().Text ) );
				lexer.Expect( "}" );
				pairs.Add( (key, joined.ToString()) );
				continue;
			}
			pairs.Add( (key, lexer.AtEnd ? "" : Unescape( lexer.Next().Text )) );
		}
		return pairs;
	}

	static string Value( List<(string Key, string Value)> pairs, string key ) => pairs.LastOrDefault( x => x.Key == key ).Value ?? "";

	public static PdaDecl ParsePda( string name, Lexer lexer )
	{
		var pairs = Pairs( lexer );
		List<string> All( string key ) => pairs.Where( x => x.Key == key && x.Value.Length > 0 ).Select( x => x.Value.ToLowerInvariant() ).ToList();
		return new PdaDecl
		{
			Name = name,
			Title = Value( pairs, "name" ),
			FullName = Value( pairs, "fullname" ),
			Icon = Value( pairs, "icon" ),
			Id = Value( pairs, "id" ),
			Post = Value( pairs, "post" ),
			Rank = Value( pairs, "title" ),
			Security = Value( pairs, "security" ),
			Emails = All( "pda_email" ),
			Audios = All( "pda_audio" ),
			Videos = All( "pda_video" ),
		};
	}

	public static EmailDecl ParseEmail( string name, Lexer lexer )
	{
		var p = Pairs( lexer );
		return new EmailDecl( name, Value( p, "from" ), Value( p, "to" ), Value( p, "subject" ), Value( p, "date" ), Value( p, "text" ) );
	}

	public static AudioDecl ParseAudio( string name, Lexer lexer )
	{
		var p = Pairs( lexer );
		return new AudioDecl( name, Value( p, "name" ), Value( p, "audio" ), Value( p, "info" ), Value( p, "preview" ) );
	}

	public static VideoDecl ParseVideo( string name, Lexer lexer )
	{
		var p = Pairs( lexer );
		return new VideoDecl( name, Value( p, "name" ), Value( p, "video" ), Value( p, "audio" ), Value( p, "info" ), Value( p, "preview" ) );
	}
}
