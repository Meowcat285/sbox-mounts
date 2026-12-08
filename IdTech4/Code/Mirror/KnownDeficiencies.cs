namespace IdTech4.Mirror;

/// <summary>
/// The one-page list of the mount's known deficiencies (<c>KNOWN_DEFICIENCIES.md</c> in this folder), read for the
/// form's tick boxes: each <c>- </c> line is one box, labelled by the text before its colon and grouped under its
/// <c>##</c> heading.
/// <para>
/// The markdown is the only copy anyone edits. Mount code can't read the repository by path (<c>System.IO</c> is a
/// prohibited API), and a packaged mount ships only its assembly and compiled assets. What it can reach: in the editor
/// the project's <c>Code</c> folder is mounted at the root of <see cref="FileSystem.Mounted"/>, so the file is read
/// there, fresh each time the form asks; and the editor then leaves a verbatim copy in the data folder, which is
/// shared with a packaged Sandbox game (both use <c>facepunch/sandbox</c>), so the packaged game reads that copy.
/// </para>
/// </summary>
public sealed class KnownDeficiencies
{
	/// <summary>Where the editor finds the markdown: the project's <c>Code</c> folder is mounted at the root.</summary>
	public const string SourcePath = "Mirror/KNOWN_DEFICIENCIES.md";

	/// <summary>The copy the editor writes for a packaged game, in <see cref="FileSystem.Data"/>. Never edited by hand.</summary>
	public const string CopyPath = Doom3Mirror.Folder + "/known_deficiencies.md";

	public sealed record Item( string Group, string Label, string Text );

	public List<Item> Items { get; } = [];

	/// <summary>The headings in the file's order.</summary>
	public List<string> Groups { get; } = [];

	/// <summary>The date after "Last updated" in the file, if it has one.</summary>
	public string Updated { get; private set; }

	/// <summary>Where it was read from, for the form and the record.</summary>
	public string Source { get; private set; }

	/// <summary>Why there is no list, when there is none.</summary>
	public string Problem { get; private set; }

	/// <summary>Reads the list where the mount can reach it, refreshing the data folder's copy when it reads the source.</summary>
	public static KnownDeficiencies Load()
	{
		string text = null, source = null, problem = null;
		try
		{
			if ( FileSystem.Mounted.FileExists( SourcePath ) )
			{
				text = FileSystem.Mounted.ReadAllText( SourcePath );
				source = $"{SourcePath} (the project's file)";
				var data = FileSystem.Data;
				data.CreateDirectory( Doom3Mirror.Folder );
				if ( !data.FileExists( CopyPath ) || data.ReadAllText( CopyPath ) != text )
					data.WriteAllText( CopyPath, text );
			}
			else if ( FileSystem.Data.FileExists( CopyPath ) )
			{
				text = FileSystem.Data.ReadAllText( CopyPath );
				source = $"data/{CopyPath} (the copy the editor last left; open the mirror's form once in the editor to refresh it)";
			}
			else
			{
				problem = $"no list: {SourcePath} isn't mounted (only the editor mounts the project's code) and there's no copy at data/{CopyPath} yet; open the mirror's form once in the editor to make one";
			}
		}
		catch ( Exception ex ) when ( ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException )
		{
			problem = $"can't read the list: {ex.Message}";
		}

		var list = text is null ? new KnownDeficiencies() : Parse( text );
		list.Source = source;
		list.Problem = problem;
		return list;
	}

	public static KnownDeficiencies Parse( string text )
	{
		var list = new KnownDeficiencies();
		string group = "";
		foreach ( var raw in text.Split( '\n' ) )
		{
			var line = raw.TrimEnd( '\r' ).Trim();
			if ( line.StartsWith( "## " ) )
			{
				group = line[3..].Trim();
				list.Groups.Add( group );
				continue;
			}
			if ( line.StartsWith( "- " ) )
			{
				var item = line[2..].Trim();
				int colon = item.IndexOf( ':' );
				var label = colon > 0 ? item[..colon].Trim() : item;
				list.Items.Add( new Item( group, label, item ) );
				continue;
			}
			int updated = line.IndexOf( "Last updated", StringComparison.OrdinalIgnoreCase );
			if ( updated >= 0 && list.Updated is null )
				list.Updated = line[(updated + "Last updated".Length)..].Trim().TrimEnd( '.' ).Trim();
		}
		return list;
	}
}
