using System.Text.Json;
using System.Text.Json.Nodes;

namespace IdTech4.Mirror;

/// <summary>
/// The saved pairs, in <see cref="FileSystem.Data"/> under <c>doom3_mirror/pairs/</c>: one folder per pair, named by the
/// mount's own running number and the time it was saved (<c>0007_20261208-153012</c>), never by dhewm3's pair number,
/// which starts again in every capture folder. Each folder holds <c>pair.json</c> (the whole record, the note
/// included), <c>dhewm3.png</c> (when the mount got it), <c>sbox.png</c> and <c>sbox_nopost.png</c>.
/// <para>
/// The editor and a packaged Sandbox game write to the same data folder; the number is taken from what's on disk at
/// the moment of saving and the time is part of the name, so the two can't overwrite each other's pairs. Stage 1's
/// flat <c>pair_&lt;n&gt;*</c> files beside <c>pairs/</c> are left alone and aren't listed.
/// </para>
/// </summary>
public static class MirrorPairs
{
	public const string Root = Doom3Mirror.Folder + "/pairs";
	public const string RecordFile = "pair.json";
	public const string Dhewm3Image = "dhewm3.png";
	public const string SboxImage = "sbox.png";
	public const string SboxImageRaw = "sbox_nopost.png";

	static readonly JsonSerializerOptions indented = new() { WriteIndented = true };

	/// <summary>A new, unused pair folder.</summary>
	public static string NewId()
	{
		var data = FileSystem.Data;
		data.CreateDirectory( Root );
		int next = 1;
		foreach ( var id in Ids() )
			next = Math.Max( next, Number( id ) + 1 );
		var stamp = DateTime.Now.ToString( "yyyyMMdd-HHmmss" );
		var name = $"{next:0000}_{stamp}";
		// Two saves in one second by two processes: take the next number.
		while ( data.DirectoryExists( $"{Root}/{name}" ) )
			name = $"{++next:0000}_{stamp}";
		data.CreateDirectory( $"{Root}/{name}" );
		return name;
	}

	/// <summary>The running number at the start of a pair's name.</summary>
	public static int Number( string id )
	{
		int end = id.IndexOf( '_' );
		return int.TryParse( end > 0 ? id[..end] : id, out var n ) ? n : 0;
	}

	public static IEnumerable<string> Ids()
	{
		var data = FileSystem.Data;
		if ( !data.DirectoryExists( Root ) )
			return [];
		return data.FindDirectory( Root ).Where( x => Number( x ) > 0 ).OrderBy( Number ).ThenBy( x => x, StringComparer.Ordinal );
	}

	public static string PathOf( string id, string file ) => $"{Root}/{id}/{file}";

	public static string FullPathOf( string id, string file ) => FileSystem.Data.GetFullPath( PathOf( id, file ) )?.Replace( '\\', '/' );

	public static JsonObject Read( string id )
	{
		var path = PathOf( id, RecordFile );
		if ( !FileSystem.Data.FileExists( path ) )
			return null;
		try
		{
			return JsonNode.Parse( FileSystem.Data.ReadAllText( path ) ) as JsonObject;
		}
		catch ( JsonException ex )
		{
			Log.Warning( $"doom3_mirror: can't read {path}: {ex.Message}" );
			return null;
		}
	}

	public static void Write( string id, JsonObject record )
	{
		FileSystem.Data.WriteAllText( PathOf( id, RecordFile ), record.ToJsonString( indented ) );
	}

	/// <summary>Changes a pair's record on disk: read, change, write.</summary>
	public static void Update( string id, Action<JsonObject> change )
	{
		var record = Read( id );
		if ( record is null )
			return;
		change( record );
		Write( id, record );
	}

	public static bool HasNote( JsonObject record ) => record?["note"] is JsonObject;

	/// <summary>Pairs whose record has no note yet, oldest first.</summary>
	public static List<string> Unnoted() => Ids().Where( id => Read( id ) is { } r && !HasNote( r ) ).ToList();
}
