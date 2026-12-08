using System.Text.Json.Nodes;
using IdTech4.Formats;

namespace IdTech4.Mirror;

/// <summary>
/// dhewm3's <c>image</c> (protocol 2): its PNG of capture <see cref="Pair"/> follows as <see cref="Chunks"/> binary
/// messages, <see cref="Bytes"/> in all, then <c>image_end</c>. Only <c>view</c>s come in between.
/// </summary>
sealed class MirrorImageStart
{
	public int Pair, Bytes, Chunks;
	public string Format;

	public static MirrorImageStart Parse( string text )
	{
		var json = JsonNode.Parse( text );
		return new MirrorImageStart
		{
			Pair = (int?)json["pair"] ?? 0,
			Bytes = (int?)json["bytes"] ?? 0,
			Chunks = (int?)json["chunks"] ?? 0,
			Format = (string)json["format"],
		};
	}
}

/// <summary>
/// dhewm3's <c>hello</c> (camera mirror protocol 1 or 2, see the doom3-camera-mirror skill): which game and map it runs and
/// the size of its window, which is also the size of its captures.
/// </summary>
sealed class MirrorHello
{
	public int Protocol;
	public string Game;
	/// <summary>As the game names it (<c>game/mars_city1</c>), or null while no map runs.</summary>
	public string Map;
	public int Width, Height;
	public float? FovX, FovY;
	/// <summary>Protocol 2: whether dhewm3 sends each capture's PNG over the socket (<c>mirror_sendImage</c>).</summary>
	public bool SendImage;
	/// <summary>The message as it came, kept so that a pair's record has its exact text.</summary>
	public string Raw;

	/// <summary>Whether a <c>capture</c> will be followed by its picture (<c>image</c>, binary chunks, <c>image_end</c>).</summary>
	public bool ImagesFollow => Protocol >= 2 && SendImage;

	public static MirrorHello Parse( string text )
	{
		var json = JsonNode.Parse( text );
		return new MirrorHello
		{
			Protocol = (int?)json["protocol"] ?? 0,
			Game = (string)json["game"],
			Map = (string)json["map"],
			Width = (int?)json["width"] ?? 0,
			Height = (int?)json["height"] ?? 0,
			FovX = (float?)json["fov_x"],
			FovY = (float?)json["fov_y"],
			SendImage = (bool?)json["send_image"] ?? false,
			Raw = text,
		};
	}

	/// <summary>The mount that has the game's maps: <c>base</c> is Doom 3's, <c>d3xp</c> Resurrection of Evil's.</summary>
	public string MountIdent => Game switch
	{
		"base" => "doom3",
		"d3xp" => "d3xp",
		_ => Game,
	};
}

/// <summary>
/// dhewm3's render view of one frame (<c>view</c>, and the same fields in <c>capture</c>), in Doom units and on Doom's
/// axes, unconverted.
/// </summary>
sealed class MirrorView
{
	public int TimeMs;
	public long Frame;
	public Vector3 Origin, Forward, Left, Up;
	public float FovX, FovY;
	public bool PlayerView, Frozen;

	/// <summary>For a capture: its pair number and dhewm3's image (full path, with <c>/</c>).</summary>
	public int Pair;
	public string Image;

	/// <summary>The message as it came.</summary>
	public string Raw;

	public static MirrorView Parse( string text )
	{
		var json = JsonNode.Parse( text );
		return new MirrorView
		{
			TimeMs = (int?)json["time_ms"] ?? 0,
			Frame = (long?)json["frame"] ?? 0,
			Origin = Vector( json["origin"] ),
			Forward = Vector( json["forward"] ),
			Left = Vector( json["left"] ),
			Up = Vector( json["up"] ),
			FovX = (float?)json["fov_x"] ?? 90,
			FovY = (float?)json["fov_y"] ?? 90,
			PlayerView = (bool?)json["player_view"] ?? true,
			Frozen = (bool?)json["frozen"] ?? false,
			Pair = (int?)json["pair"] ?? 0,
			Image = (string)json["image"],
			Raw = text,
		};
	}

	static Vector3 Vector( JsonNode node ) => node is JsonArray { Count: 3 } a ? new Vector3( (float)a[0], (float)a[1], (float)a[2] ) : Vector3.Zero;

	/// <summary>
	/// The view's turn on Doom's axes. The mount takes a map's positions and axes as they are (Doom and s&amp;box both have
	/// x forward, y left, z up, in inches), so this is the same rotation that a map entity's <c>rotation</c> key gives.
	/// </summary>
	public Rotation Rotation => MapEntity.FromAxes( Forward, Left, Up );
}
