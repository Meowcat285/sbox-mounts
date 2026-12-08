using System.Text.Json.Nodes;

namespace IdTech4.Mirror;

/// <summary>
/// The note form of the camera mirror: both pictures of a pair and the user's note on what differs, written into the
/// pair's record (<see cref="MirrorPairs"/>). <see cref="Doom3Mirror"/> owns its object and opens it on each capture and
/// from the list of pairs without a note (F7, <c>doom3_mirror_notes</c>). Captures render without UI, so it never ends
/// up in a picture.
/// </summary>
public partial class Doom3MirrorForm : PanelComponent
{
	/// <summary>
	/// The styles, in the assembly: a packaged mount ships no <c>.scss</c> (only its dll and compiled assets), and a
	/// PanelComponent only looks for one beside its source.
	/// </summary>
	const string Css = """
		doom3mirrorform { position: absolute; left: 0; top: 0; width: 100%; height: 100%; flex-direction: column; padding: 12px 16px; gap: 8px;
			background-color: rgba( 12, 14, 18, 0.94 ); color: #d8dce2; font-family: Roboto; font-size: 13px; pointer-events: all; }
		doom3mirrorform.closed { display: none; pointer-events: none; }
		.row { flex-direction: row; align-items: center; gap: 6px; }
		.col { flex-direction: column; gap: 4px; }
		.grow { flex-grow: 1; flex-shrink: 1; }
		.header { flex-direction: row; align-items: center; gap: 10px; flex-shrink: 0; }
		.title { font-size: 17px; font-weight: 700; color: #ffffff; }
		.dim { color: #8a919c; font-size: 12px; }
		.warn { color: #e6b450; font-size: 12px; }
		.body { flex-direction: row; flex-grow: 1; flex-shrink: 1; gap: 12px; min-height: 0; }
		.pictures { flex-direction: column; flex-grow: 1; flex-shrink: 1; gap: 6px; min-width: 0; }
		.pair { flex-direction: row; gap: 6px; flex-grow: 1; flex-shrink: 1; min-height: 0; }
		.pair.stacked { flex-direction: column; }
		.picture { flex-direction: column; flex-grow: 1; flex-shrink: 1; flex-basis: 0; gap: 3px; min-width: 0; min-height: 0; }
		.picture .frame { flex-grow: 1; flex-shrink: 1; min-height: 0; background-color: #000000; border: 1px solid #2c323b; }
		.picture .pic { width: 100%; height: 100%; object-fit: contain; background-repeat: no-repeat; background-position: center; }
		.picview { width: 100%; height: 100%; position: relative; cursor: crosshair; }
		.picview .pic { position: absolute; left: 0; top: 0; pointer-events: none; }
		.picview .region { position: absolute; border: 2px solid #ffd21a; background-color: rgba( 255, 210, 26, 0.06 ); pointer-events: none; }
		.picview .region.selected { border: 2px solid #4ac0ff; background-color: rgba( 74, 192, 255, 0.10 ); }
		.picview .region.preview { border: 1px dashed #ffffff; background-color: rgba( 255, 255, 255, 0.06 ); }
		.picview .region .number { position: absolute; left: 0; top: -20px; padding: 0 5px; background-color: rgba( 0, 0, 0, 0.8 ); color: #ffd21a; font-size: 13px; font-weight: 700; }
		.picview .region.selected .number { color: #4ac0ff; }
		.regionrow { flex-shrink: 0; flex-direction: column; gap: 3px; padding: 4px 6px; border-left: 3px solid #ffd21a; background-color: rgba( 255, 255, 255, 0.03 ); }
		.regionrow.selected { border-left: 3px solid #4ac0ff; background-color: rgba( 74, 192, 255, 0.08 ); }
		.regionrow .num { font-weight: 700; color: #ffd21a; width: 22px; }
		.picture .missing { flex-grow: 1; align-items: center; justify-content: center; color: #8a919c; text-align: center; padding: 20px; }
		.fields { flex-direction: column; width: 560px; flex-shrink: 0; gap: 8px; overflow: scroll; padding-right: 6px; }
		.section { flex-shrink: 0; flex-direction: column; gap: 4px; padding: 6px 8px; background-color: rgba( 255, 255, 255, 0.04 ); border-radius: 4px; }
		.section .head { font-weight: 700; color: #ffffff; font-size: 13px; }
		.group { color: #9fb3c8; font-size: 12px; margin-top: 4px; }
		.wrap { flex-direction: row; flex-wrap: wrap; gap: 4px; }
		.btn, .toggle { padding: 3px 8px; border-radius: 3px; background-color: #262c35; border: 1px solid #39414d; color: #d8dce2; cursor: pointer; font-size: 12px; }
		.btn, .toggle, label { flex-shrink: 0; }
		.btn:hover, .toggle:hover { background-color: #323a46; }
		.toggle.on { background-color: #2f5d8a; border: 1px solid #4a86c0; color: #ffffff; }
		.verdict .toggle { font-size: 13px; padding: 5px 10px; }
		.btn.primary { background-color: #2f6f3f; border: 1px solid #47a05d; color: #ffffff; font-size: 14px; padding: 6px 14px; }
		.btn.quiet { background-color: transparent; }
		.area { flex-direction: column; gap: 2px; }
		.area .row { gap: 2px; }
		.area .toggle { width: 46px; height: 22px; padding: 0; }
		TextEntry { background-color: #0d1014; border: 1px solid #39414d; padding: 4px 6px; color: #ffffff; font-size: 13px; width: 100%; }
		TextEntry.tall { height: 72px; }
		TextEntry.taller { height: 110px; }
		.list { flex-direction: column; gap: 2px; overflow: scroll; flex-grow: 1; }
		.list .item { flex-direction: row; gap: 14px; padding: 5px 8px; background-color: rgba( 255, 255, 255, 0.04 ); cursor: pointer; }
		.list .item:hover { background-color: #2a3340; }
		.list .item.noted { color: #8a919c; }
		.footer { flex-direction: row; gap: 8px; align-items: center; flex-shrink: 0; }
		""";

	public enum Mode { Closed, Pair, List }

	public Mode Showing { get; private set; } = Mode.Closed;
	public bool IsOpen => Showing != Mode.Closed;

	/// <summary>Something was changed in the note since the pair was opened; a new capture then waits in the list.</summary>
	public bool Busy { get; private set; }

	string pairId;
	JsonObject record;
	KnownDeficiencies known;
	List<string> unnoted = [];
	List<(string Id, JsonObject Record)> listed = [];
	bool listAll;
	string message;
	int version;

	Texture dhewm3Picture, sboxPicture, sboxPictureRaw;

	// The note's fields.
	string summary = "", description = "", newDifferences = "";
	string verdict, severity;
	readonly HashSet<string> ticked = [];
	readonly HashSet<string> kinds = [];
	readonly HashSet<string> areas = [];

	// The boxes drawn on the pictures (MirrorPictureView), in the pictures' pixels.
	public List<MirrorRegion> Regions { get; } = [];
	public int Selected { get; private set; } = -1;
	/// <summary>The box being dragged out, before it's let go.</summary>
	public Rect? DrawingPreview { get; set; }

	public void Select( int index )
	{
		Selected = index >= 0 && index < Regions.Count ? index : -1;
		version++;
	}

	public void AddRegion( Rect rect )
	{
		Regions.Add( new MirrorRegion { X = rect.Left, Y = rect.Top, Width = rect.Width, Height = rect.Height } );
		Selected = Regions.Count - 1;
		Changed();
	}

	public void RegionsChanged() => Changed();

	void DeleteRegion( int index )
	{
		if ( index < 0 || index >= Regions.Count )
			return;
		Regions.RemoveAt( index );
		Selected = -1;
		Changed();
	}

	void SetRegionComment( int index, string text )
	{
		if ( index >= 0 && index < Regions.Count && Regions[index].Comment != text )
		{
			Regions[index].Comment = text ?? "";
			Busy = true;
		}
	}

	void SetRegionAbout( int index, string about )
	{
		if ( index < 0 || index >= Regions.Count )
			return;
		Regions[index].About = about;
		Changed();
	}

	void SetRegionKnown( int index, KnownDeficiencies.Item item )
	{
		if ( index < 0 || index >= Regions.Count )
			return;
		var r = Regions[index];
		bool same = r.KnownLabel == item?.Label && r.KnownGroup == item?.Group;
		r.KnownGroup = same ? null : item?.Group;
		r.KnownLabel = same ? null : item?.Label;
		Changed();
	}

	int PictureWidth => (int?)record?["width"] ?? dhewm3Picture?.Width ?? sboxPicture?.Width ?? 0;
	int PictureHeight => (int?)record?["height"] ?? dhewm3Picture?.Height ?? sboxPicture?.Height ?? 0;

	// How the pictures are shown.
	bool flip, stacked, flipShowsSbox, sboxWithoutPost;

	static readonly string[] Kinds = ["lighting", "colour", "geometry", "material", "GUI", "particles", "missing content", "position", "other"];
	static readonly string[] Severities = ["slight", "clear", "severe"];
	static readonly string[][] AreaGrid = [["top left", "top", "top right"], ["left", "centre", "right"], ["bottom left", "bottom", "bottom right"]];

	public string Summary { get => summary; set { if ( summary != value ) { summary = value ?? ""; Changed(); } } }
	public string Description { get => description; set { if ( description != value ) { description = value ?? ""; Changed(); } } }
	public string NewDifferences { get => newDifferences; set { if ( newDifferences != value ) { newDifferences = value ?? ""; Changed(); } } }

	void Changed()
	{
		Busy = true;
		version++;
	}

	string styleKey;

	/// <summary>
	/// The engine caches an inline sheet by its key, so the key carries the text's hash: an edited sheet (a hotload)
	/// is parsed anew instead of the cached old one being used.
	/// </summary>
	void LoadStyles()
	{
		var key = $"doom3mirrorform:{Css.GetHashCode():x8}";
		if ( key == styleKey || Panel is null )
			return;
		if ( styleKey is not null )
			Panel.StyleSheet.Remove( styleKey );
		Panel.StyleSheet.AddInline( Css, key );
		styleKey = key;
	}

	protected override void OnEnabled()
	{
		base.OnEnabled();
		styleKey = null;
		LoadStyles();
		Panel.AcceptsFocus = true;
		Apply();
	}

	protected override void OnUpdate()
	{
		LoadStyles();
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		FreePictures();
	}

	protected override void OnDestroy()
	{
		FreePictures();
		base.OnDestroy();
	}

	protected override int BuildHash() => HashCode.Combine( version, Showing );

	/// <summary>Puts the open/closed state on the panel; the panel takes the keyboard while open.</summary>
	void Apply()
	{
		if ( Panel is null )
			return;
		Panel.SetClass( "closed", !IsOpen );
		if ( IsOpen )
			Panel.Focus();
		else
			Panel.Blur();
		version++;
		StateHasChanged();
	}

	/// <summary>Opens a pair: its pictures and its note, if it has one.</summary>
	public void ShowPair( string id )
	{
		var r = MirrorPairs.Read( id );
		if ( r is null )
		{
			message = $"pair {id} has no readable record";
			ShowList();
			return;
		}
		pairId = id;
		record = r;
		known = KnownDeficiencies.Load();
		LoadNote( r["note"] as JsonObject );
		LoadPictures();
		unnoted = MirrorPairs.Unnoted();
		message = null;
		Busy = false;
		Showing = Mode.Pair;
		Apply();
	}

	public void ShowList()
	{
		unnoted = MirrorPairs.Unnoted();
		listed = MirrorPairs.Ids().Reverse().Select( id => (id, MirrorPairs.Read( id )) ).Where( x => x.Item2 is not null && (listAll || !MirrorPairs.HasNote( x.Item2 )) ).ToList();
		Showing = Mode.List;
		Apply();
	}

	public void Close()
	{
		Showing = Mode.Closed;
		Busy = false;
		FreePictures();
		Apply();
	}

	/// <summary>Something changed on disk: a new pair, or dhewm3's picture arrived. The note being typed is kept.</summary>
	public void Refresh()
	{
		unnoted = MirrorPairs.Unnoted();
		if ( Showing == Mode.Pair && pairId is not null && MirrorPairs.Read( pairId ) is { } r )
		{
			var hadPicture = dhewm3Picture is not null;
			record["dhewm3_image"] = r["dhewm3_image"]?.DeepClone();
			if ( !hadPicture )
				LoadPictures();
		}
		else if ( Showing == Mode.List )
		{
			ShowList();
			return;
		}
		version++;
		StateHasChanged();
	}

	void LoadNote( JsonObject note )
	{
		summary = (string)note?["summary"] ?? "";
		description = (string)note?["description"] ?? "";
		newDifferences = note?["new_differences"] is JsonArray lines ? string.Join( "\n", lines.Select( x => (string)x ) ) : "";
		verdict = (string)note?["verdict"];
		severity = (string)note?["severity"];
		ticked.Clear();
		if ( note?["known_deficiencies"] is JsonArray ks )
			foreach ( var k in ks.OfType<JsonObject>() )
				ticked.Add( Key( (string)k["group"], (string)k["label"] ) );
		kinds.Clear();
		if ( note?["kinds"] is JsonArray kn )
			foreach ( var k in kn )
				kinds.Add( (string)k );
		areas.Clear();
		if ( note?["areas"] is JsonArray ar )
			foreach ( var a in ar )
				areas.Add( (string)a );
		Regions.Clear();
		Selected = -1;
		DrawingPreview = null;
		if ( note?["regions"] is JsonArray rs )
			foreach ( var r in rs.OfType<JsonObject>() )
				Regions.Add( MirrorRegion.FromJson( r ) );
	}

	static string Key( string group, string label ) => $"{group}\n{label}";

	void Save( bool next )
	{
		if ( pairId is null )
			return;
		var knownTicked = new JsonArray();
		// The ticked boxes are kept as text (heading and label), so a note still reads right after the list changes.
		var listedKeys = new HashSet<string>();
		if ( known is not null )
			foreach ( var item in known.Items )
			{
				var key = Key( item.Group, item.Label );
				listedKeys.Add( key );
				if ( ticked.Contains( key ) )
					knownTicked.Add( new JsonObject { ["group"] = item.Group, ["label"] = item.Label, ["text"] = item.Text } );
			}
		// A box ticked in an older note whose line has left the list since: kept as it was.
		foreach ( var key in ticked.Where( k => !listedKeys.Contains( k ) ) )
		{
			var parts = key.Split( '\n', 2 );
			knownTicked.Add( new JsonObject { ["group"] = parts[0], ["label"] = parts.Length > 1 ? parts[1] : "", ["text"] = null, ["no_longer_listed"] = true } );
		}

		var note = new JsonObject
		{
			["saved"] = DateTime.Now.ToString( "o" ),
			["summary"] = summary.Trim(),
			["verdict"] = verdict,
			["known_deficiencies"] = knownTicked,
			["new_differences"] = new JsonArray( newDifferences.Split( '\n' ).Select( x => x.Trim() ).Where( x => x.Length > 0 ).Select( x => (JsonNode)x ).ToArray() ),
			["kinds"] = new JsonArray( Kinds.Where( kinds.Contains ).Select( x => (JsonNode)x ).ToArray() ),
			["severity"] = severity,
			["areas"] = new JsonArray( AreaGrid.SelectMany( x => x ).Where( areas.Contains ).Select( x => (JsonNode)x ).ToArray() ),
			["description"] = description.Trim(),
			["regions"] = new JsonArray( Regions.Select( ( r, i ) => (JsonNode)r.ToJson( i + 1, PictureWidth, PictureHeight ) ).ToArray() ),
			["known_list"] = new JsonObject { ["source"] = known?.Source, ["updated"] = known?.Updated },
		};
		note["annotated_images"] = WriteAnnotated();
		MirrorPairs.Update( pairId, r => r["note"] = note );
		Log.Info( $"doom3_mirror: note saved in pair {pairId}: {summary.Trim()}" );
		Busy = false;
		var saved = pairId;
		unnoted = MirrorPairs.Unnoted();
		if ( next && unnoted.FirstOrDefault( x => x != saved ) is { } following )
			ShowPair( following );
		else if ( next )
			ShowList();
		else
		{
			record = MirrorPairs.Read( saved ) ?? record;
			message = "saved";
			version++;
			StateHasChanged();
		}
	}

	/// <summary>Copies of the pictures with the boxes burned in (<c>*_annotated.png</c>); the pictures themselves stay clean.</summary>
	JsonArray WriteAnnotated()
	{
		var written = new JsonArray();
		var data = FileSystem.Data;
		foreach ( var (file, annotated) in new[] { (MirrorPairs.Dhewm3Image, "dhewm3_annotated.png"), (MirrorPairs.SboxImage, "sbox_annotated.png") } )
		{
			var target = MirrorPairs.PathOf( pairId, annotated );
			try
			{
				if ( Regions.Count == 0 )
				{
					if ( data.FileExists( target ) )
						data.DeleteFile( target );
					continue;
				}
				var source = MirrorPairs.PathOf( pairId, file );
				if ( !data.FileExists( source ) )
					continue;
				var png = MirrorRegion.Annotate( data.ReadAllBytes( source ).ToArray(), Regions );
				if ( png is null )
					continue;
				data.WriteAllBytes( target, png );
				written.Add( annotated );
			}
			catch ( Exception ex ) when ( ex is System.IO.IOException or ArgumentException or InvalidOperationException )
			{
				Log.Warning( $"doom3_mirror: {annotated} not written: {ex.Message}" );
			}
		}
		return written;
	}

	void LoadPictures()
	{
		FreePictures();
		dhewm3Picture = LoadPicture( MirrorPairs.Dhewm3Image );
		sboxPicture = LoadPicture( MirrorPairs.SboxImage );
		sboxPictureRaw = LoadPicture( MirrorPairs.SboxImageRaw );
	}

	Texture LoadPicture( string file )
	{
		var path = MirrorPairs.PathOf( pairId, file );
		if ( !FileSystem.Data.FileExists( path ) )
			return null;
		try
		{
			return Bitmap.CreateFromBytes( FileSystem.Data.ReadAllBytes( path ).ToArray() )?.ToTexture( false );
		}
		catch ( Exception ex ) when ( ex is System.IO.IOException or ArgumentException or InvalidOperationException )
		{
			Log.Warning( $"doom3_mirror: can't show {path}: {ex.Message}" );
			return null;
		}
	}

	void FreePictures()
	{
		dhewm3Picture?.Dispose();
		sboxPicture?.Dispose();
		sboxPictureRaw?.Dispose();
		dhewm3Picture = sboxPicture = sboxPictureRaw = null;
	}

	Texture SboxShown => sboxWithoutPost ? sboxPictureRaw : sboxPicture;
	string SboxLabel => sboxWithoutPost ? "s&box, without post-processing" : "s&box, with the camera's post-processing";

	void Toggle( HashSet<string> set, string value )
	{
		if ( !set.Remove( value ) )
			set.Add( value );
		Changed();
	}

	void SetVerdict( string value )
	{
		verdict = verdict == value ? null : value;
		Changed();
	}

	void SetSeverity( string value )
	{
		severity = severity == value ? null : value;
		Changed();
	}

	void SetView( bool flipped, bool above ) { flip = flipped; stacked = above; version++; }
	void FlipPicture() { flipShowsSbox = !flipShowsSbox; version++; }
	void TogglePost() { sboxWithoutPost = !sboxWithoutPost; version++; }
	void ToggleListAll() { listAll = !listAll; ShowList(); }

	string Title
	{
		get
		{
			if ( record is null )
				return "";
			var time = (int?)record["time_ms"] is { } ms ? $"{ms / 1000f:0.000} s" : "?";
			return $"Pair {pairId}  ·  {record["game"]} {record["map"]}  ·  game time {time}  ·  dhewm3's pair {record["dhewm3_pair"]}";
		}
	}

	string Dhewm3Status
	{
		get
		{
			var status = record?["dhewm3_image"] as JsonObject;
			return $"{(string)status?["status"] ?? "?"}: {(string)status?["detail"] ?? ""}";
		}
	}

	static string Describe( string id, JsonObject r )
	{
		var time = (int?)r["time_ms"] is { } ms ? $"{ms / 1000f:0.0} s" : "?";
		var picture = (string)(r["dhewm3_image"] as JsonObject)?["status"] ?? "?";
		return $"{r["map"]}  ·  {time}  ·  dhewm3 #{r["dhewm3_pair"]}  ·  dhewm3 picture: {picture}";
	}
}
