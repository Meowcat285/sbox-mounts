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

	/// <summary>
	/// The map's current objectives (the objective items, package 4d): title, text and the screenshot's image, in the order
	/// given. They're the map's, not the session's: the game's list is the player's (+0x1400), which no persistent key
	/// carries to the next map, so a new map starts with none (<see cref="MapStarted"/>), and saves keep them with the map.
	/// </summary>
	public IReadOnlyList<(string Title, string Text, string Shot)> Objectives => objectives;

	/// <summary>The PDA's <c>missionobjective</c>, which <c>target_primaryobjective</c> sets (0x10099b10); the game's default text until then.</summary>
	public string MissionObjective { get; private set; } = DefaultMission;

	/// <summary>What idTarget_SetPrimaryObjective sets without a <c>text</c> key (0x10099b37).</summary>
	public const string DefaultMission = "#str_04253";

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

	/// <summary>On the host: an objective given (GiveObjective, 0x10081490: added at the end, whatever is there already).</summary>
	public void AddObjective( string title, string text, string shot )
	{
		if ( !IsHostHere )
			return;
		objectives.Add( (title ?? "", text ?? "", shot ?? "") );
		Changed();
	}

	/// <summary>On the host: an objective done (CompleteObjective, 0x100817a0): the first with that title, ignoring case, goes.</summary>
	public void CompleteObjective( string title )
	{
		if ( !IsHostHere )
			return;
		int index = objectives.FindIndex( x => string.Equals( x.Title, title ?? "", StringComparison.OrdinalIgnoreCase ) );
		if ( index < 0 )
			return;
		objectives.RemoveAt( index );
		Changed();
	}

	/// <summary>On the host: the PDA's mission objective (idTarget_SetPrimaryObjective).</summary>
	public void SetMissionObjective( string text )
	{
		if ( !IsHostHere || MissionObjective == (text ??= DefaultMission) )
			return;
		MissionObjective = text;
		Changed();
	}

	/// <summary>On the host, as a map starts: its objectives and mission objective are none and the default.</summary>
	internal void MapStarted()
	{
		if ( !IsHostHere || (objectives.Count == 0 && MissionObjective == DefaultMission) )
			return;
		objectives.Clear();
		MissionObjective = DefaultMission;
		Changed();
	}

	/// <summary>The map's part of the store, for a save's map part (see <see cref="Doom3SaveState"/>), or null when it's as a map starts.</summary>
	internal JsonObject WriteMap()
	{
		if ( objectives.Count == 0 && MissionObjective == DefaultMission )
			return null;
		return new JsonObject
		{
			["objectives"] = new JsonArray( objectives.Select( x => (JsonNode)new JsonArray( x.Title, x.Text, x.Shot ) ).ToArray() ),
			["mission"] = MissionObjective,
		};
	}

	/// <summary>On the host: the map's part as <see cref="WriteMap"/> gave it, null for none.</summary>
	internal void RestoreMap( JsonNode saved )
	{
		if ( !IsHostHere )
			return;
		objectives.Clear();
		objectives.AddRange( (saved?["objectives"] as JsonArray ?? []).OfType<JsonArray>().Where( x => x.Count == 3 ).Select( x => ((string)x[0], (string)x[1], (string)x[2]) ) );
		MissionObjective = (string)saved?["mission"] ?? DefaultMission;
		Changed();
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
		string.Join( Entry, objectives.Select( x => $"{x.Title}{Part}{x.Text}{Part}{x.Shot}" ) ), MissionObjective );

	/// <summary>Adds the store to what a save keeps (see <see cref="Doom3SaveState"/>).</summary>
	internal void Write( JsonObject saved )
	{
		static JsonArray Array( IEnumerable<string> list ) => new( list.Select( x => (JsonNode)x ).ToArray() );
		saved["pdas"] = Array( pdas );
		saved["videos"] = Array( videos );
		saved["emails"] = Array( emails );
		// The objectives are the map's: its save part has them (WriteMap).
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
		// A session part's "objectives" (saves before package 4d, where nothing wrote any) is left: they come with the map.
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
		MissionObjective = lines.Length > 4 && lines[4].Length > 0 ? lines[4] : DefaultMission;
		Version++;
	}
}
