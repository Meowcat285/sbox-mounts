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
	public Rotation Value( string name, Rotation value ) => Keep( name, value, Json, RotationOf );

	public static JsonNode Json( Vector3 v ) => new JsonArray( v.x, v.y, v.z );
	public static JsonNode Json( Rotation r ) => new JsonArray( r.x, r.y, r.z, r.w );
	public static Vector3 VectorOf( JsonNode node ) => new( (float)node[0], (float)node[1], (float)node[2] );
	public static Rotation RotationOf( JsonNode node ) => new( (float)node[0], (float)node[1], (float)node[2], (float)node[3] );
}
