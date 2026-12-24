using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// A corpse, a gib or a hanging lamp as a map has it lie or hang: where each body of its articulated figure is is in the
/// entity's <c>body</c> keys, in the world, as the game's editor left them. The entity's own origin says nothing.
/// </summary>
/// <remarks>
/// What the keys are to the figure was read off the maps: with a body's place as below, both bodies of every constraint of
/// Mars City 2's corpses put its anchor in the same place, to a thousandth of a unit.
/// </remarks>
static class PlacedFigure
{
	const string BodyKey = "body ";

	/// <summary>What the figure's bodies are placed by.</summary>
	const string RestPose = "af_pose";

	/// <summary>
	/// Where a model's joints are in the world with its figure's bodies as an entity has them, or null if it places none.
	/// </summary>
	public static Transform[] Joints( IdTech4Mount mount, MapEntity entity, Md5Mesh mesh, ArticulatedFigure figure, ModelDecl model )
	{
		var placed = new Dictionary<string, Transform>( StringComparer.OrdinalIgnoreCase );
		foreach ( var key in entity.Values.Keys )
			if ( key.StartsWith( BodyKey, StringComparison.OrdinalIgnoreCase ) && entity.Floats( key, 6 ) is { } at )
				placed[key[BodyKey.Length..].Trim()] = new Transform( new Vector3( at[0], at[1], at[2] ), Rotation.From( at[3], at[4], at[5] ) );
		if ( placed.Count == 0 )
			return null;

		var path = mount.Decls.Resolve( model ).Animations.Where( x => x.Name == RestPose ).SelectMany( x => x.Paths ).FirstOrDefault();
		var rest = path is not null && mount.ReadAnimation( path, mesh ) is { } animation
			? Md5Anim.ToModel( animation.ReadFrame( 0 ), x => mesh.Joints[x].Parent ) : mesh.Joints.Select( x => x.Pose ).ToArray();
		var indices = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < mesh.Joints.Count; i++ )
			indices.TryAdd( mesh.Joints[i].Name, i );
		Vector3? Find( string joint ) => indices.TryGetValue( joint, out int index ) ? rest[index].Position : null;

		// Where the bodies have the joints that they turn.
		var held = new Dictionary<int, Transform>();
		foreach ( var body in figure.Bodies )
			if ( body.Joint is not null && indices.TryGetValue( body.Joint, out int joint ) && placed.TryGetValue( body.Name, out var now ) )
				held.TryAdd( joint, now.ToWorld( body.Rest( Find ).ToLocal( rest[joint] ) ) );
		if ( held.Count == 0 )
			return null;

		// Bodies only turn their joints (all have "mod orientation"), which stay as far from their parents as they are at
		// rest. The first one also says where the model is.
		int first = held.Keys.Min();
		var root = held[first].ToWorld( rest[first].ToLocal( Transform.Zero ) );
		var joints = new Transform[rest.Length];
		for ( int i = 0; i < joints.Length; i++ )
		{
			int parent = mesh.Joints[i].Parent;
			joints[i] = parent < 0 ? root.ToWorld( rest[i] ) : joints[parent].ToWorld( rest[parent].ToLocal( rest[i] ) );
			if ( held.TryGetValue( i, out var turned ) )
				joints[i] = joints[i].WithRotation( turned.Rotation );
		}
		return joints;
	}

	/// <summary>A mesh's surfaces bent by its joints, in the space that those are given in, with a skin's materials if there's one.</summary>
	public static IEnumerable<Surface3D> Bend( Md5Mesh mesh, Transform[] joints, SkinDecl skin )
	{
		var moves = joints.Select( ( x, i ) => x.ToWorld( mesh.Joints[i].Pose.ToLocal( Transform.Zero ) ) ).ToArray();
		foreach ( var surface in mesh.Surfaces )
		{
			var positions = new Vector3[surface.Positions.Length];
			for ( int i = 0; i < positions.Length; i++ )
				foreach ( var (joint, weight) in surface.Weights[i] )
					positions[i] += moves[joint].PointToWorld( surface.Positions[i] ) * weight;
			yield return new Surface3D
			{
				Material = skin is null ? surface.Material : ModelSkins.Map( skin, surface.Material ),
				Positions = positions,
				TexCoords = surface.TexCoords,
				Indices = surface.Indices,
				Colors = surface.Colors,
			};
		}
	}
}
