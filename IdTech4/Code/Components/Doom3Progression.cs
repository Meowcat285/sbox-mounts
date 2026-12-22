using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>
/// What the players of a session have found, shared by all of them (progression belongs to the session,
/// not to whoever picked it up): the PDAs (<c>pda</c> decl names, in the order they were found), the video disks
/// (<c>video</c> decls), emails given apart from a PDA (<c>idTarget_GiveEmail</c>), the items carried (keycards, power
/// cells) and what the map gives (objectives, security). The host owns it and sends the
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
/// <para>
/// PDAs, videos, emails and items go on to the next map in the game's persistent keys; objectives, security names and the
/// clearance aren't among them, so they're the map's (<see cref="MapStarted"/>), and saves keep them with it.
/// </para>
/// </summary>
public sealed class Doom3Progression : GameObjectSystem<Doom3Progression>
{
	readonly List<string> pdas = [];
	readonly List<string> videos = [];
	readonly List<string> emails = [];
	readonly List<(string Title, string Text, string Shot)> objectives = [];
	readonly List<CarriedItem> items = [];
	readonly List<string> securityNames = [];

	/// <summary>
	/// An item the players carry (an idItem with <c>inv_carry</c>), by the <c>inv_*</c> keys of it that anything reads. The
	/// keys were given their text as the item spawned, so <see cref="Name"/> is what doors' <c>requires</c> says too.
	/// </summary>
	public sealed record CarriedItem( string Name, string Icon, string Text, string Id, bool IsPowerCell );

	/// <summary>The PDAs found, by <c>pda</c> decl name in lower case; the first is the player's own.</summary>
	public IReadOnlyList<string> Pdas => pdas;

	/// <summary>The video disks found, by <c>video</c> decl name.</summary>
	public IReadOnlyList<string> Videos => videos;

	/// <summary>Emails given apart from a PDA (<c>idTarget_GiveEmail</c>), by <c>email</c> decl name: shown in the first PDA after its own.</summary>
	public IReadOnlyList<string> Emails => emails;

	/// <summary>
	/// The map's current objectives (the objective items): title, text and the screenshot's image, in the order
	/// given. They're the map's, not the session's: the game's list is the player's (+0x1400), which no persistent key
	/// carries to the next map, so a new map starts with none (<see cref="MapStarted"/>), and saves keep them with the map.
	/// </summary>
	public IReadOnlyList<(string Title, string Text, string Shot)> Objectives => objectives;

	/// <summary>The PDA's <c>missionobjective</c>, which <c>target_primaryobjective</c> sets (0x10099b10); the game's default text until then.</summary>
	public string MissionObjective { get; private set; } = DefaultMission;

	/// <summary>The items carried, in the order they were found. The same one can be there more than once (power cells).</summary>
	public IReadOnlyList<CarriedItem> Items => items;

	/// <summary>
	/// The <c>inv_name</c>s of the PDAs taken on this map (idPlayer +0x139C), which the GUIs of doors locked by a PDA look for:
	/// a player who looks at a GUI gives it each as a state that's 1 (0x10071ac0 on).
	/// </summary>
	public IReadOnlyList<string> SecurityNames => securityNames;

	/// <summary>
	/// The first PDA's security if it isn't its own any more, else null: <c>idTarget_GiveSecurity</c> writes over it
	/// (0x10079600), and so does the player's spawn, which makes it <see cref="NoClearance"/> on every map after the one the
	/// PDA was found on.
	/// </summary>
	public string Clearance { get; private set; }

	/// <summary>The security that a PDA with none is shown with, and the first one has as a map starts.</summary>
	public const string NoClearance = "#str_00066";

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
	/// with it, and <paramref name="securityName"/> (the item's <c>inv_name</c>) is one of <see cref="SecurityNames"/> from
	/// then on. Gives whether it was new.
	/// </summary>
	public bool GivePda( IdTech4Mount mount, string name, string securityName = null )
	{
		if ( !IsHostHere )
			return false;
		bool newName = !string.IsNullOrEmpty( securityName ) && !securityNames.Contains( securityName, StringComparer.OrdinalIgnoreCase );
		if ( newName )
			securityNames.Add( securityName );
		name = PdaName( name );
		if ( pdas.Contains( name ) )
		{
			if ( newName )
				Changed();
			return false;
		}
		pdas.Add( name );
		if ( mount?.Decls.Pdas.GetValueOrDefault( name ) is { } decl )
			foreach ( var video in decl.Videos )
				if ( !videos.Contains( video ) )
					videos.Add( video );
		Changed();
		return true;
	}

	/// <summary>The PDA that an item's <c>pda_name</c> is: <c>personal</c> without one.</summary>
	internal static string PdaName( string name ) => string.IsNullOrWhiteSpace( name ) ? "personal" : name.Trim().ToLowerInvariant();

	/// <summary>On the host: an email given apart from a PDA (GiveEmail 0x10081fc0), once.</summary>
	public bool GiveEmail( string name )
	{
		if ( !IsHostHere || string.IsNullOrWhiteSpace( name ) || emails.Contains( name = name.Trim().ToLowerInvariant() ) )
			return false;
		emails.Add( name );
		Changed();
		return true;
	}

	/// <summary>On the host: the first PDA's security clearance (<c>idTarget_GiveSecurity</c>).</summary>
	public void SetClearance( string text )
	{
		if ( !IsHostHere || Clearance == text )
			return;
		Clearance = text;
		Changed();
	}

	/// <summary>On the host: an item to carry (GiveInventoryItem 0x10080f50: added at the end, whatever is there already).</summary>
	public void GiveItem( CarriedItem item )
	{
		if ( !IsHostHere )
			return;
		items.Add( item );
		Changed();
		if ( item.IsPowerCell )
			Doom3GuiFocus.Get( Scene )?.PowerCellsChanged();
	}

	/// <summary>Whether an item of a name is carried (FindInventoryItem 0x10070b90: ignoring case).</summary>
	public bool HasItem( string name ) => IndexOfItem( name ) >= 0;

	int IndexOfItem( string name ) => string.IsNullOrEmpty( name ) ? -1 : items.FindIndex( x => string.Equals( x.Name, name, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>On the host: the first item of a name isn't carried any more (RemoveInventoryItem 0x10083200). Gives whether there was one.</summary>
	public bool RemoveItem( string name )
	{
		int index = IsHostHere ? IndexOfItem( name ) : -1;
		if ( index < 0 )
			return false;
		bool powerCell = items[index].IsPowerCell;
		items.RemoveAt( index );
		Changed();
		if ( powerCell )
			Doom3GuiFocus.Get( Scene )?.PowerCellsChanged();
		return true;
	}

	/// <summary>How many of the items carried are power cells (Resurrection of Evil's <c>inv_powercell</c>), which its machines' GUIs show.</summary>
	public int PowerCells => items.Count( x => x.IsPowerCell );

	/// <summary>
	/// On the host: whether what a door or trigger <c>requires</c> is there (idGameLocal::RequirementMet 0x10038850): nothing
	/// is, for no name, and for whatever isn't a player; else the item has to be carried, and with
	/// <paramref name="removeItem"/> it's used up.
	/// </summary>
	internal bool RequirementMet( GameObject activator, string requires, bool removeItem )
	{
		if ( string.IsNullOrEmpty( requires ) || Doom3Entity.PlayerOf( activator ) is null )
			return true;
		if ( !HasItem( requires ) )
			return false;
		if ( removeItem )
			RemoveItem( requires );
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

	bool IsMapPartNew => objectives.Count == 0 && securityNames.Count == 0 && Clearance is null && MissionObjective == DefaultMission;

	/// <summary>On the host, as a map starts: its objectives, mission objective and security are none and the default.</summary>
	internal void MapStarted()
	{
		var clearance = pdas.Count > 0 ? NoClearance : null;
		if ( !IsHostHere || IsMapPartNew && clearance is null )
			return;
		objectives.Clear();
		securityNames.Clear();
		Clearance = clearance;
		MissionObjective = DefaultMission;
		Changed();
	}

	/// <summary>The map's part of the store, for a save's map part (see <see cref="Doom3SaveState"/>), or null when it's as a map starts.</summary>
	internal JsonObject WriteMap()
	{
		if ( IsMapPartNew )
			return null;
		return new JsonObject
		{
			["objectives"] = new JsonArray( objectives.Select( x => (JsonNode)new JsonArray( x.Title, x.Text, x.Shot ) ).ToArray() ),
			["mission"] = MissionObjective,
			["security"] = Array( securityNames ),
			["clearance"] = Clearance,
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
		// Saves from before there were any have neither.
		securityNames.Clear();
		securityNames.AddRange( (saved?["security"] as JsonArray ?? []).Select( x => (string)x ) );
		Clearance = (string)saved?["clearance"];
		Changed();
	}

	/// <summary>The players who have been given the PDA itself on this map, so that one who drops it isn't given another.</summary>
	readonly HashSet<GameObject> givenPda = [];

	/// <summary>
	/// On the host, each frame on a Doom 3 map: once the session has a PDA, every player has the PDA itself, which shows it,
	/// also one who comes or respawns later (the game's player has it from the start, <c>player_doommarine</c>'s
	/// <c>weapon</c>, and it opens nothing before the first). A new player's own weapons come first.
	/// </summary>
	internal void GivePdaWeapons()
	{
		if ( pdas.Count == 0 || !IsHostHere || pdaLook < PdaLookSeconds )
			return;
		using var _ = ScopeGivePda.Start();
		pdaLook = 0;
		GivePdaWeapons( null );
	}

	RealTimeSince pdaLook;
	const float PdaLookSeconds = 0.5f;
	static readonly Sandbox.Diagnostics.ProfileScope ScopeGivePda = new( "Doom3Progression.GivePda" );

	/// <summary>On the host: as <see cref="GivePdaWeapons()"/>, now for the players there, <paramref name="taker"/> first and in any case.</summary>
	internal void GivePdaWeapons( GameObject taker )
	{
		if ( Doom3ScriptSystem.Get( Scene )?.AnyGame is not { } game || game.FindWeapon( Formats.WeaponDecls.Pda ) is null )
			return;
		givenPda.RemoveWhere( x => !x.IsValid() );
		foreach ( var player in Scene.GetAllComponents<PlayerController>().ToArray() )
		{
			var go = player.GameObject;
			if ( go != taker && givenPda.Contains( go ) || player.Components.GetInDescendantsOrSelf<BaseInventoryComponent>() is not { } inventory )
				continue;
			// A new player gets what they start with, or what a save has for them, in their first frames.
			if ( go != taker && !inventory.Items.Any() )
				continue;
			givenPda.Add( go );
			if ( !inventory.Items.OfType<Doom3Weapon>().Any( x => x.IsPda ) )
				inventory.Pickup( $"mount://{game.Ident}/{IdTech4Mount.WeaponPath( Formats.WeaponDecls.Pda )}" );
		}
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

	// Sent as one string: the lists split by group separators (the texts have line breaks), their entries by unit separators,
	// an entry's parts by record separators.
	const char List = '\u001d', Entry = '\u001f', Part = '\u001e';

	internal string Write() => string.Join( List,
		string.Join( Entry, pdas ), string.Join( Entry, videos ), string.Join( Entry, emails ),
		string.Join( Entry, objectives.Select( x => $"{x.Title}{Part}{x.Text}{Part}{x.Shot}" ) ), MissionObjective,
		string.Join( Entry, items.Select( x => string.Join( Part, x.Name, x.Icon, x.Text, x.Id, x.IsPowerCell ? "1" : "" ) ) ),
		string.Join( Entry, securityNames ), Clearance ?? "" );

	/// <summary>Adds the store to what a save keeps (see <see cref="Doom3SaveState"/>).</summary>
	internal void Write( JsonObject saved )
	{
		saved["pdas"] = Array( pdas );
		saved["videos"] = Array( videos );
		saved["emails"] = Array( emails );
		saved["items"] = new JsonArray( items.Select( x => (JsonNode)new JsonArray( x.Name, x.Icon, x.Text, x.Id, x.IsPowerCell ) ).ToArray() );
		// The objectives and the security are the map's: its save part has them (WriteMap).
	}

	static JsonArray Array( IEnumerable<string> list ) => new( list.Select( x => (JsonNode)x ).ToArray() );

	/// <summary>On the host: the store becomes what a save kept, and clients are sent it.</summary>
	internal void Restore( JsonObject saved )
	{
		if ( !IsHostHere )
			return;
		IEnumerable<JsonNode> Saved( string name ) => saved[name] as JsonArray ?? [];
		void Set( List<string> list, string name )
		{
			list.Clear();
			list.AddRange( Saved( name ).Select( x => (string)x ) );
		}
		Set( pdas, "pdas" );
		Set( videos, "videos" );
		Set( emails, "emails" );
		items.Clear();
		items.AddRange( Saved( "items" ).OfType<JsonArray>().Where( x => x.Count == 5 ).Select( x => new CarriedItem( (string)x[0], (string)x[1], (string)x[2], (string)x[3], (bool)x[4] ) ) );
		// A session part's "objectives" (older saves, where nothing wrote any) is left: they come with the map.
		Changed();
	}

	/// <summary>On a client: the host's whole store.</summary>
	internal void Read( string data )
	{
		if ( IsHostHere )
			return;
		var lists = (data ?? "").Split( List );
		static IEnumerable<string> Entries( string[] lists, int i ) => i < lists.Length && lists[i].Length > 0 ? lists[i].Split( Entry ) : [];
		pdas.Clear();
		pdas.AddRange( Entries( lists, 0 ) );
		videos.Clear();
		videos.AddRange( Entries( lists, 1 ) );
		emails.Clear();
		emails.AddRange( Entries( lists, 2 ) );
		objectives.Clear();
		foreach ( var entry in Entries( lists, 3 ) )
		{
			var parts = entry.Split( Part );
			objectives.Add( (parts.ElementAtOrDefault( 0 ) ?? "", parts.ElementAtOrDefault( 1 ) ?? "", parts.ElementAtOrDefault( 2 ) ?? "") );
		}
		MissionObjective = lists.Length > 4 && lists[4].Length > 0 ? lists[4] : DefaultMission;
		items.Clear();
		foreach ( var entry in Entries( lists, 5 ) )
		{
			var parts = entry.Split( Part );
			if ( parts.Length == 5 )
				items.Add( new CarriedItem( parts[0], parts[1], parts[2], parts[3], parts[4] == "1" ) );
		}
		securityNames.Clear();
		securityNames.AddRange( Entries( lists, 6 ) );
		Clearance = lists.Length > 7 && lists[7].Length > 0 ? lists[7] : null;
		Version++;
	}
}
