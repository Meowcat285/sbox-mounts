using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// What the players of a session have found, shared by all of them (user, 2026-12-11: progression belongs to the session,
/// not to whoever picked it up): the PDAs (<c>pda</c> decl names, in the order they were found), the video disks
/// (<c>video</c> decls) and, for Phase 4, emails given apart from a PDA and the objectives. The host owns it and sends the
/// whole of it to everyone whenever it changes, and to a client with the state it asks for (<see cref="Doom3EntitySync"/>),
/// which it does on a Doom 3 map and, on any other, once the host has a Doom 3 weapon such as the PDA. What each player's
/// PDA screen shows of it (page, selection, what's been read, playback) is that player's own (<see cref="Doom3Pda"/>).
/// <para>
/// In the game these are the player's inventory (idInventory's PDA and video names, base gamex86.dll: idPlayer +0x138C and
/// +0x13AC), which GivePDA (0x10082410) adds to: a PDA with no name is <c>personal</c>, one already found isn't added again,
/// and a PDA's <c>pda_video</c>s come with it. That's kept, with the session in the player's place. The first one found is
/// the list's entry 0, which the game shows as the player's own (their name, the videos); in the campaign that's the
/// personal PDA.
/// </para>
/// </summary>
public sealed class Doom3Progression : GameObjectSystem<Doom3Progression>
{
	readonly List<string> pdas = [];
	readonly List<string> videos = [];
	readonly List<string> emails = [];
	readonly List<(string Title, string Text, string Shot)> objectives = [];

	/// <summary>The PDAs found, by <c>pda</c> decl name in lower case; the first is the player's own.</summary>
	public IReadOnlyList<string> Pdas => pdas;

	/// <summary>The video disks found, by <c>video</c> decl name.</summary>
	public IReadOnlyList<string> Videos => videos;

	/// <summary>For Phase 4 (<c>idTarget_GiveEmail</c>): emails given apart from a PDA, by <c>email</c> decl name. Nothing writes it yet.</summary>
	public IReadOnlyList<string> Emails => emails;

	/// <summary>For Phase 4 (<c>target_primaryobjective</c> and the objective items): the current objectives. Nothing writes it yet.</summary>
	public IReadOnlyList<(string Title, string Text, string Shot)> Objectives => objectives;

	/// <summary>Goes up with every change, so screens showing it know to look again.</summary>
	public int Version { get; private set; }

	public Doom3Progression( Scene scene ) : base( scene )
	{
	}

	static bool IsHostHere => !Networking.IsActive || Networking.IsHost;

	/// <summary>
	/// On the host: a PDA found (GivePDA): <c>personal</c> for no name, nothing if it's been found already; its videos come
	/// with it. Gives whether it was new.
	/// </summary>
	public bool GivePda( IdTech4Mount mount, string name )
	{
		if ( !IsHostHere )
			return false;
		name = string.IsNullOrWhiteSpace( name ) ? "personal" : name.Trim().ToLowerInvariant();
		if ( pdas.Contains( name ) )
			return false;
		pdas.Add( name );
		if ( mount?.Decls.Pdas.GetValueOrDefault( name ) is { } decl )
			foreach ( var video in decl.Videos )
				if ( !videos.Contains( video ) )
					videos.Add( video );
		Changed();
		return true;
	}

	/// <summary>On the host: a video disk found.</summary>
	public bool GiveVideo( string name )
	{
		if ( !IsHostHere || string.IsNullOrWhiteSpace( name ) || videos.Contains( name = name.Trim().ToLowerInvariant() ) )
			return false;
		videos.Add( name );
		Changed();
		return true;
	}

	void Changed()
	{
		Version++;
		Send();
	}

	/// <summary>
	/// On the host: the whole store, if there's anything in it, to the clients that messages go to now (everyone, or
	/// <c>Rpc.FilterInclude</c>'s).
	/// </summary>
	internal void Send()
	{
		if ( Version > 0 && Networking.IsActive && Networking.IsHost )
			Doom3Weapon.ReceiveProgression( Write() );
	}

	// Sent as one string: each list on a line of its own, entries split by unit separators, an objective's parts by record separators.
	const char Entry = '\u001f', Part = '\u001e';

	internal string Write() => string.Join( '\n',
		string.Join( Entry, pdas ), string.Join( Entry, videos ), string.Join( Entry, emails ),
		string.Join( Entry, objectives.Select( x => $"{x.Title}{Part}{x.Text}{Part}{x.Shot}" ) ) );

	/// <summary>Adds the store to what a save keeps (see <see cref="Doom3SaveState"/>).</summary>
	internal void Write( JsonObject saved )
	{
		static JsonArray Array( IEnumerable<string> list ) => new( list.Select( x => (JsonNode)x ).ToArray() );
		saved["pdas"] = Array( pdas );
		saved["videos"] = Array( videos );
		saved["emails"] = Array( emails );
		saved["objectives"] = new JsonArray( objectives.Select( x => (JsonNode)new JsonArray( x.Title, x.Text, x.Shot ) ).ToArray() );
	}

	/// <summary>On the host: the store becomes what a save kept, and clients are sent it.</summary>
	internal void Restore( JsonObject saved )
	{
		if ( !IsHostHere )
			return;
		IEnumerable<JsonNode> List( string name ) => saved[name] as JsonArray ?? [];
		void Set( List<string> list, string name )
		{
			list.Clear();
			list.AddRange( List( name ).Select( x => (string)x ) );
		}
		Set( pdas, "pdas" );
		Set( videos, "videos" );
		Set( emails, "emails" );
		objectives.Clear();
		objectives.AddRange( List( "objectives" ).OfType<JsonArray>().Where( x => x.Count == 3 ).Select( x => ((string)x[0], (string)x[1], (string)x[2]) ) );
		Changed();
	}

	/// <summary>On a client: the host's whole store.</summary>
	internal void Read( string data )
	{
		if ( IsHostHere )
			return;
		var lines = (data ?? "").Split( '\n' );
		static IEnumerable<string> Entries( string[] lines, int i ) => i < lines.Length && lines[i].Length > 0 ? lines[i].Split( Entry ) : [];
		pdas.Clear();
		pdas.AddRange( Entries( lines, 0 ) );
		videos.Clear();
		videos.AddRange( Entries( lines, 1 ) );
		emails.Clear();
		emails.AddRange( Entries( lines, 2 ) );
		objectives.Clear();
		foreach ( var entry in Entries( lines, 3 ) )
		{
			var parts = entry.Split( Part );
			objectives.Add( (parts.ElementAtOrDefault( 0 ) ?? "", parts.ElementAtOrDefault( 1 ) ?? "", parts.ElementAtOrDefault( 2 ) ?? "") );
		}
		Version++;
	}
}
