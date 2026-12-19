using System.IO.Compression;
using System.Text;

namespace IdTech4.Formats;

/// <summary>
/// The files of a game's pk4 archives, which are zips. Paths are in lower case with forward slashes.
/// </summary>
public sealed class GameFiles : IDisposable
{
	readonly record struct Entry( Archive Archive, string Name );

	sealed class Archive( Func<Stream> open ) : IDisposable
	{
		readonly object gate = new();
		ZipArchive zip;

		ZipArchive Zip => zip ??= new ZipArchive( open(), ZipArchiveMode.Read );

		public string[] ReadNames()
		{
			lock ( gate )
				return Zip.Entries.Select( x => x.FullName ).Where( x => !x.EndsWith( '/' ) ).ToArray();
		}

		public byte[] Read( string name )
		{
			lock ( gate )
			{
				var entry = Zip.GetEntry( name );
				using var stream = entry.Open();
				var data = new byte[entry.Length];
				stream.ReadExactly( data );
				return data;
			}
		}

		public void Dispose()
		{
			lock ( gate )
				zip?.Dispose();
		}
	}

	readonly List<Archive> archives = [];
	readonly Dictionary<string, Entry> files = [];
	readonly Dictionary<string, List<string>> folders = [];
	volatile bool disposed;

	public IEnumerable<string> Paths => files.Keys;

	/// <summary>Add an archive, whose files replace those that were there before.</summary>
	public void Add( Func<Stream> open )
	{
		var archive = new Archive( open );
		archives.Add( archive );
		foreach ( var name in archive.ReadNames() )
		{
			var path = Normalize( name );
			if ( files.TryAdd( path, new Entry( archive, name ) ) )
			{
				var folder = path[..Math.Max( path.LastIndexOf( '/' ), 0 )];
				if ( !folders.TryGetValue( folder, out var contents ) )
					folders[folder] = contents = [];
				contents.Add( path );
			}
			else
			{
				files[path] = new Entry( archive, name );
			}
		}
	}

	public bool Has( string path ) => files.ContainsKey( path );

	/// <summary>How many archives were added.</summary>
	public int ArchiveCount => archives.Count;

	/// <summary>Which archive a file is read from, counted from 0 in the order they were added, or -1 if there's no such file.</summary>
	public int ArchiveOf( string path ) => files.TryGetValue( path, out var entry ) ? archives.IndexOf( entry.Archive ) : -1;

	/// <summary>A file's contents. Any thread may ask, as streamed textures are read again on the engine's workers.</summary>
	public byte[] Read( string path )
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		return files.TryGetValue( path, out var entry ) ? entry.Archive.Read( entry.Name ) : throw new FileNotFoundException( $"No such file: {path}" );
	}

	public string ReadText( string path ) => Encoding.Latin1.GetString( Read( path ) );

	/// <summary>
	/// The files right inside a folder, in order of their paths, whichever game folder they're from.
	/// </summary>
	/// <remarks>
	/// Decls keep the first definition of a name, which for Resurrection of Evil is what the game does where checked:
	/// dhewm3 with fs_game d3xp spawned item_medkit_small with d3xp def/d3xp-items.def's <c>inv_name</c> (#str_02917,
	/// "Med Kit"), not base def/items.def's (#str_02919, "Armor Shard"; the same probe in base printed "Armor Shard", so
	/// getKey gives the text), and d3xp-items sorts first. Which rule the game follows isn't known beyond that: "first by
	/// path" and "the game folder's own files first" differ only on models/characters/player/arm2_invis (base
	/// characters.mtr, d3xp d3xpmp.mtr), not checked.
	/// </remarks>
	public IEnumerable<string> In( string folder, string extension ) =>
		folders.TryGetValue( folder, out var contents ) ? contents.Where( x => x.EndsWith( extension ) ).Order( StringComparer.Ordinal ) : [];

	/// <summary>The files in a folder and the folders under it, in order of their paths (RoE's fx decls are in fx/hunter/...).</summary>
	public IEnumerable<string> InTree( string folder, string extension ) =>
		folders.Where( x => x.Key == folder || x.Key.StartsWith( folder + "/", StringComparison.Ordinal ) )
			.SelectMany( x => x.Value ).Where( x => x.EndsWith( extension ) ).Order( StringComparer.Ordinal );

	public static string Normalize( string path ) => path.Trim().Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();

	public static string WithoutExtension( string path )
	{
		int dot = path.LastIndexOf( '.' );
		return dot > path.LastIndexOf( '/' ) ? path[..dot] : path;
	}

	/// <remarks>The lists of files stay as they are, since a worker may be looking a file up.</remarks>
	public void Dispose()
	{
		disposed = true;
		foreach ( var archive in archives )
			archive.Dispose();
	}
}
