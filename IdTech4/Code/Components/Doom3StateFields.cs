using System.Text.Json.Nodes;

namespace IdTech4;

/// <summary>A component of a map entity with state that changes while the map runs, which a save of the map keeps.</summary>
interface IDoom3Saved
{
	/// <summary>What its state is written under, in the entity's record.</summary>
	string StateName { get; }

	/// <summary>
	/// Goes through every field of the state: each is given to <paramref name="state"/> and set to what that returns. The
	/// same code writes, checks and reads, so what's written is what's read. It has to have been set up as at its start
	/// first, as reading replaces what that gave it.
	/// </summary>
	void KeepState( Doom3StateFields state );
}

/// <summary>
/// The fields of one component's state (see <see cref="IDoom3Saved"/>), being written, checked or read. One at its type's
/// default isn't written, and reads back as that default.
/// </summary>
sealed class Doom3StateFields
{
	enum Mode { Write, Check, Read }

	readonly Mode mode;
	readonly JsonObject json;

	Doom3StateFields( Mode mode, JsonObject json ) => (this.mode, this.json) = (mode, json);

	/// <summary>Whether what the fields are set to is the save's, for what has to follow from them.</summary>
	public bool IsReading => mode == Mode.Read;

	/// <summary>A component's state, or null if every field is at its default. Changes nothing.</summary>
	public static JsonObject Write( IDoom3Saved component )
	{
		var json = new JsonObject();
		component.KeepState( new Doom3StateFields( Mode.Write, json ) );
		return json.Count > 0 ? json : null;
	}

	/// <summary>Throws if a state can't be read into a component, which keeps the one it has.</summary>
	public static void Check( IDoom3Saved component, JsonObject json ) => component.KeepState( new Doom3StateFields( Mode.Check, json ?? [] ) );

	public static void Read( IDoom3Saved component, JsonObject json ) => component.KeepState( new Doom3StateFields( Mode.Read, json ?? [] ) );

	T Keep<T>( string name, T value, Func<T, JsonNode> write, Func<JsonNode, T> read )
	{
		if ( mode == Mode.Write )
		{
			if ( !EqualityComparer<T>.Default.Equals( value, default ) )
				json[name] = write( value );
			return value;
		}
		var saved = json[name] is { } node ? read( node ) : default;
		return IsReading ? saved : value;
	}

	public bool Value( string name, bool value ) => Keep( name, value, x => x, x => (bool)x );
	public int Value( string name, int value ) => Keep( name, value, x => x, x => (int)x );
	public long Value( string name, long value ) => Keep( name, value, x => x, x => (long)x );
	public float Value( string name, float value ) => Keep( name, value, x => x, x => (float)x );
	public string Value( string name, string value ) => Keep( name, value, x => x, x => (string)x );
	public Vector3 Value( string name, Vector3 value ) => Keep( name, value, Json, VectorOf );
	public Vector4 Value( string name, Vector4 value ) => Keep( name, value, Json, Vector4Of );
	public Rotation Value( string name, Rotation value ) => Keep( name, value, Json, RotationOf );

	/// <summary>A text that the rest is checked by: the save's while checking too.</summary>
	public string Text( string name, string value )
	{
		if ( mode != Mode.Write )
			return (string)json[name];
		if ( value is not null )
			json[name] = value;
		return value;
	}

	/// <summary>
	/// For what's only written once something has changed it, its zeros included: whether that's so, of the component while
	/// writing and of the save while checking or reading.
	/// </summary>
	public bool Has( string name, bool changed )
	{
		if ( mode != Mode.Write )
			return json[name] is not null;
		if ( changed )
			json[name] = true;
		return changed;
	}

	/// <summary>
	/// A list, where null is written as nothing and an empty one as empty. Gives the save's (null if it has none), or null
	/// while writing.
	/// </summary>
	public List<T> List<T>( string name, IEnumerable<T> list, Func<T, JsonNode> write, Func<JsonNode, T> read )
	{
		if ( mode != Mode.Write )
			return (json[name] as JsonArray)?.Select( read ).ToList();
		if ( list is not null )
			json[name] = new JsonArray( list.Select( write ).ToArray() );
		return null;
	}

	/// <summary>
	/// A part that its owner writes and reads by itself, null for nothing. Gives the save's, or null while writing. While
	/// checking, the owner has to read it without keeping what it read.
	/// </summary>
	public JsonObject Part( string name, Func<JsonObject> write )
	{
		if ( mode != Mode.Write )
			return json[name]?.AsObject();
		if ( write() is { } part )
			json[name] = part;
		return null;
	}

	public static JsonNode Json( Vector4 v ) => new JsonArray( v.x, v.y, v.z, v.w );
	public static Vector4 Vector4Of( JsonNode node ) => new( (float)node[0], (float)node[1], (float)node[2], (float)node[3] );
	public static JsonNode Json( Vector3 v ) => new JsonArray( v.x, v.y, v.z );
	public static JsonNode Json( Rotation r ) => new JsonArray( r.x, r.y, r.z, r.w );
	public static Vector3 VectorOf( JsonNode node ) => new( (float)node[0], (float)node[1], (float)node[2] );
	public static Rotation RotationOf( JsonNode node ) => new( (float)node[0], (float)node[1], (float)node[2], (float)node[3] );
}
