using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// The record that the mount's surface shader lights by, for a light that moves (one that's bound to a door or
/// another entity that moves). The record holds the light's planes in the world, so it's made again here whenever
/// the light has moved, and the light's fog strength points the shader at it. Lights that stay put get theirs when
/// the map is built.
/// </summary>
/// <remarks>
/// The record's texture is made at run time rather than kept in the scene, which only keeps what can be found again
/// by name. The image indices are bindless, so they hold for the session that built the map, as every light's do.
/// </remarks>
[Title( "Doom 3 Light Record" ), Category( "Doom 3" ), Icon( "lightbulb" )]
public sealed class Doom3LightRecord : Component
{
	// What a record is: its four planes, then its images, whether it's ambient, and a mark that it's one, then where it
	// lights from. Keep in step with the mount's surface shader.
	public const int Texels = 6;
	public const float Mark = 1234.5f;
	const int Tag = 5;

	/// <summary>The light's planes about its entity's origin, before they're turned and moved into the world.</summary>
	[Property] public Vector4 S { get; set; }
	[Property] public Vector4 T { get; set; }
	[Property] public Vector4 Q { get; set; }
	[Property] public Vector4 Falloff { get; set; }

	/// <summary>Bindless indices of the light's projected and falloff images, or -1 for white.</summary>
	[Property] public int Image { get; set; } = -1;
	[Property] public int FalloffImage { get; set; } = -1;
	[Property] public bool Ambient { get; set; }

	/// <summary>How the entity is turned from this object (projected lights point the object at their target).</summary>
	[Property] public Rotation Turn { get; set; } = Rotation.Identity;

	/// <summary>
	/// Where the entity's origin is from this object: the light's box (its planes) is about the origin. The game lights
	/// from, and casts shadows from, the origin moved by <c>light_center</c> (dhewm3's light dump: a point light's
	/// <c>global_light_origin</c> is <c>origin + center</c>), which is where this object is.
	/// </summary>
	[Property] public Vector3 Origin { get; set; }

	Texture record;
	Transform written;

	/// <summary>
	/// A record's data, for planes in the world and the point in the world the light lights from (its origin moved by
	/// <c>light_center</c> for a point light, its origin for a projected one).
	/// </summary>
	public static float[] Data( LightPlanes planes, int image, int falloff, bool ambient, Vector3 lightOrigin ) =>
	[
		planes.S.x, planes.S.y, planes.S.z, planes.S.w,
		planes.T.x, planes.T.y, planes.T.z, planes.T.w,
		planes.Q.x, planes.Q.y, planes.Q.z, planes.Q.w,
		planes.Falloff.x, planes.Falloff.y, planes.Falloff.z, planes.Falloff.w,
		image, falloff, ambient ? 1 : 0, Mark,
		lightOrigin.x, lightOrigin.y, lightOrigin.z, 1,
	];

	/// <summary>
	/// What a light's fog strength is set to so that the shader finds a record: one and a little more, which is as
	/// strong as fog is by default. Null if the record's index doesn't fit.
	/// </summary>
	public static float? StrengthFor( Texture record ) =>
		record is null || record.Index <= 0 || record.Index >= 1 << 17 ? null : 1 + ((record.Index << 3) | Tag) / (float)(1 << 20);

	Vector3 WorldOrigin => WorldTransform.PointToWorld( Origin );

	float[] WorldData => Data( new LightPlanes( S, T, Q, Falloff ).ToWorld( WorldRotation * Turn, WorldOrigin ), Image, FalloffImage, Ambient, WorldPosition );

	protected override void OnEnabled()
	{
		record ??= Texture.Create( Texels, 1, ImageFormat.RGBA32323232F ).WithName( $"{GameObject.Name} record" )
			.WithData( WorldData ).Finish();
		written = WorldTransform;
		// The light may be off now (start_off), and be turned on later.
		if ( Components.Get<Light>( FindMode.EverythingInSelf ) is { } light && StrengthFor( record ) is { } strength )
			light.FogStrength = strength;
	}

	protected override void OnDestroy()
	{
		record?.Dispose();
		record = null;
	}

	protected override void OnPreRender()
	{
		if ( record is null || WorldTransform == written )
			return;
		Rewrite();
	}

	/// <summary>Writes the record again now, after its planes or images changed (a light's radius or material, see <see cref="Doom3Light"/>).</summary>
	internal void Rewrite()
	{
		if ( record is null )
			return;
		written = WorldTransform;
		record.Update<float>( WorldData );
	}
}
