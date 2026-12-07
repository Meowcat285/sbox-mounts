using System.Globalization;
using System.Text;

namespace IdTech4.Weapons;

/// <summary>
/// The scripted input of a <c>doom3-weapon-capture</c> trace file, so the same input can be played in the mount as in
/// dhewm3: <c>at &lt;time&gt; &lt;action&gt; [args]</c> runs at the start of that tic, <c>hold &lt;button&gt; t0-t1</c> holds
/// a button from tic t0 up to (not including) t1. Times are seconds (tic = round(seconds * 60)) or tics with a <c>t</c>
/// suffix. <c>map</c>, <c>set</c> (but <c>duration</c>) and <c>record</c> lines are taken as read.
/// </summary>
public sealed class WeaponTrace
{
	public readonly record struct Action( int Tic, string Name, string[] Args, int Line );
	public readonly record struct Hold( string Button, int From, int To, int Line );

	public List<Action> Actions { get; } = [];
	public List<Hold> Holds { get; } = [];
	public int DurationTics { get; private set; } = 600;
	public List<string> Errors { get; } = [];

	public static WeaponTrace Parse( string text )
	{
		var trace = new WeaponTrace();
		var lines = (text ?? "").Split( '\n' );
		for ( int i = 0; i < lines.Length; i++ )
		{
			var line = lines[i];
			int hash = line.IndexOf( '#' );
			if ( hash >= 0 )
				line = line[..hash];
			var parts = line.Split( (char[])[' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries );
			if ( parts.Length == 0 )
				continue;
			switch ( parts[0].ToLowerInvariant() )
			{
				case "set" when parts.Length >= 3 && parts[1].Equals( "duration", StringComparison.OrdinalIgnoreCase ):
					trace.DurationTics = Tic( parts[2] );
					break;
				case "at" when parts.Length >= 3:
					trace.Actions.Add( new Action( Tic( parts[1] ), parts[2].ToLowerInvariant(), parts[3..], i + 1 ) );
					break;
				case "hold" when parts.Length >= 3:
				{
					var range = parts[2].Split( '-' );
					if ( range.Length == 2 )
						trace.Holds.Add( new Hold( parts[1].ToLowerInvariant(), Tic( range[0] ), Tic( range[1] ), i + 1 ) );
					else
						trace.Errors.Add( $"line {i + 1}: bad range '{parts[2]}'" );
					break;
				}
				case "map":
				case "set":
				case "record":
					break;
				default:
					trace.Errors.Add( $"line {i + 1}: '{parts[0]}' isn't played" );
					break;
			}
		}
		return trace;
	}

	/// <summary>A time as a tic: seconds times 60 rounded, or a number of tics with a <c>t</c> suffix.</summary>
	public static int Tic( string text )
	{
		if ( text.EndsWith( 't' ) && int.TryParse( text[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tics ) )
			return tics;
		return double.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds ) ? (int)Math.Round( seconds * 60, MidpointRounding.AwayFromZero ) : 0;
	}

	/// <summary>Whether a button is held at a tic (a <c>press</c> of it holds it for that tic alone).</summary>
	public bool IsHeld( string button, int tic )
	{
		foreach ( var hold in Holds )
			if ( hold.From <= tic && tic < hold.To && Same( hold.Button, button ) )
				return true;
		foreach ( var action in Actions )
			if ( action.Tic == tic && action.Name == "press" && action.Args.Length > 0 && Same( action.Args[0], button ) )
				return true;
		return false;
	}

	static bool Same( string a, string b ) => a.Equals( b, StringComparison.OrdinalIgnoreCase ) || a is "fire" && b is "attack" || a is "attack" && b is "fire";

	public IEnumerable<Action> ActionsAt( int tic ) => Actions.Where( x => x.Tic == tic );
}

/// <summary>
/// Writes a weapon timeline in the <c>doom3-weapon-capture</c> schema (<c>timeline.jsonl</c>): a <c>weapon</c> record per
/// tic and the events. Only what the mount covers is written (no eye, bob, lag or kick parts).
/// </summary>
public sealed class WeaponTimeline
{
	readonly TextWriter writer;

	public WeaponTimeline( TextWriter writer ) => this.writer = writer;

	public int Tic { get; set; }
	public int Ms { get; set; }

	public sealed class Sample
	{
		public string Weapon;
		public int Slot = -1;
		public string State;
		public string Status;
		public string Anim;
		public int AnimFrame, AnimFrames, AnimTime, AnimStart;
		public bool Flash;
		public int Clip = -1, ClipSize, Reserve;
		public string AmmoType;
	}

	public static string StatusName( WeaponStatus status ) => status switch
	{
		WeaponStatus.Ready => "ready",
		WeaponStatus.OutOfAmmo => "outofammo",
		WeaponStatus.Reloading => "reload",
		WeaponStatus.Holstered => "holstered",
		WeaponStatus.Rising => "rising",
		_ => "lowering",
	};

	StringBuilder Begin( string type )
	{
		var sb = new StringBuilder();
		sb.Append( "{\"tic\":" ).Append( Tic ).Append( ",\"ms\":" ).Append( Ms ).Append( ",\"type\":" ).Append( Quote( type ) );
		return sb;
	}

	void End( StringBuilder sb )
	{
		sb.Append( '}' );
		writer.WriteLine( sb.ToString() );
	}

	public void Weapon( Sample s )
	{
		var sb = Begin( "weapon" );
		sb.Append( ",\"weapon\":" ).Append( Quote( s.Weapon ) ).Append( ",\"slot\":" ).Append( s.Slot );
		sb.Append( ",\"state\":" ).Append( Quote( s.State ) ).Append( ",\"status\":" ).Append( Quote( s.Status ) );
		sb.Append( ",\"anim\":{\"name\":" ).Append( Quote( s.Anim ) ).Append( ",\"frame\":" ).Append( s.AnimFrame ).Append( ",\"frames\":" ).Append( s.AnimFrames )
			.Append( ",\"time\":" ).Append( s.AnimTime ).Append( ",\"start\":" ).Append( s.AnimStart ).Append( '}' );
		sb.Append( ",\"flash\":" ).Append( s.Flash ? "true" : "false" );
		sb.Append( ",\"ammo\":{\"clip\":" ).Append( s.Clip ).Append( ",\"clip_size\":" ).Append( s.ClipSize ).Append( ",\"reserve\":" ).Append( s.Reserve )
			.Append( ",\"type\":" ).Append( Quote( s.AmmoType ?? "" ) ).Append( '}' );
		End( sb );
	}

	public void WeaponState( string weapon, string state )
	{
		var sb = Begin( "weapon_state" );
		sb.Append( ",\"weapon\":" ).Append( Quote( weapon ) ).Append( ",\"state\":" ).Append( Quote( state ) );
		End( sb );
	}

	public void Projectile( string def, Vector3 origin, Vector3 dir, float speed )
	{
		var sb = Begin( "projectile" );
		sb.Append( ",\"name\":" ).Append( Quote( def ) ).Append( ",\"def\":" ).Append( Quote( def ) ).Append( ",\"owner\":\"player1\"" );
		sb.Append( ",\"origin\":" ).Append( Vec( origin ) ).Append( ",\"dir\":" ).Append( Vec( dir ) ).Append( ",\"speed\":" ).Append( Num( speed ) );
		End( sb );
	}

	/// <summary>A sound started: <paramref name="entity"/> is what it plays on, the view weapon (<c>player1_weapon</c>, as dhewm3 names it) or the projectile in the hand.</summary>
	public void SoundStart( string shader, int channel, string entity = "player1_weapon" )
	{
		var sb = Begin( "sound_start" );
		sb.Append( ",\"entity\":" ).Append( Quote( entity ) ).Append( ",\"shader\":" ).Append( Quote( shader ) ).Append( ",\"channel\":" ).Append( channel )
			.Append( ",\"channel_name\":" ).Append( Quote( SoundChannel.Name( channel ) ) );
		End( sb );
	}

	public void SoundStop( int channel )
	{
		var sb = Begin( "sound_stop" );
		sb.Append( ",\"entity\":\"player1_weapon\",\"channel\":" ).Append( channel ).Append( ",\"channel_name\":" ).Append( Quote( SoundChannel.Name( channel ) ) );
		End( sb );
	}

	public void Input( string action, bool ok, string error = null )
	{
		var sb = Begin( "input" );
		sb.Append( ",\"action\":" ).Append( Quote( action ) ).Append( ",\"ok\":" ).Append( ok ? "true" : "false" );
		if ( error is not null )
			sb.Append( ",\"error\":" ).Append( Quote( error ) );
		End( sb );
	}

	public void Flush() => writer.Flush();

	static string Num( float v ) => MathF.Round( v, 4 ).ToString( "0.####", CultureInfo.InvariantCulture );
	static string Vec( Vector3 v ) => $"[{Num( v.x )},{Num( v.y )},{Num( v.z )}]";

	static string Quote( string s )
	{
		if ( s is null )
			return "null";
		var sb = new StringBuilder( "\"" );
		foreach ( var ch in s )
		{
			if ( ch is '"' or '\\' )
				sb.Append( '\\' );
			sb.Append( ch < ' ' ? ' ' : ch );
		}
		return sb.Append( '"' ).ToString();
	}
}
