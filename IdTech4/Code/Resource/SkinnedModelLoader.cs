using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Builds a model that has a skeleton, with its animations and how it goes limp.
/// </summary>
/// <param name="path">The path of its mesh.</param>
/// <param name="skins">What finds its skins.</param>
/// <param name="decls">The declarations that use it, which have its animations.</param>
/// <param name="isActor">Whether it's a character, monster or player, which is flesh unless its materials say otherwise.</param>
/// <param name="actorFigure">For one of those, the articulated figure that its entityDefs give it and the declaration they
/// name, whose pose the figure's bodies are placed by; none for one without.</param>
sealed class SkinnedModelLoader( string path, ModelSkins skins, IReadOnlyList<ModelDecl> decls, bool isActor, (ModelDecl Model, string Figure) actorFigure ) : WeakLoader<Model>
{
	/// <summary>What bodies of figures are positioned by.</summary>
	const string FigurePose = "af_pose";

	static readonly string[] loopingNames = ["idle", "walk", "run", "stand", "loop", "cycle", "fly", "hover", "swim"];

	/// <summary>How far joints can twist that the game doesn't let twist at all.</summary>
	const float Twist = 15;
	const float MaxSwing = 89;

	protected override bool AlwaysKept => true;

	protected override Model Create()
	{
		Md5Mesh mesh;
		try
		{
			mesh = new Md5Mesh( Host.Files.ReadText( path ) );
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IndexOutOfRangeException )
		{
			Log.Warning( $"Can't load {path}: {ex.Message}" );
			return null;
		}

		var builder = Model.Builder.WithName( Path );
		foreach ( var joint in mesh.Joints )
			builder.AddBone( joint.Name, joint.Pose.Position, joint.Pose.Rotation, joint.Parent < 0 ? null : mesh.Joints[joint.Parent].Name );

		var meshes = new MeshBuilder( Host, builder );
		// A weapon's world model draws what faces the viewer (its muzzle flash) on a joint of its own (IdTech4Mount.SpriteJoints,
		// Doom3Weapon.AddWorldSprites); elsewhere a skinned sprite stays a card that moves with the mesh.
		var surfaces = Host.IsWeaponWorldMesh( path ) ? mesh.Surfaces.Where( x => !IdTech4Mount.FacesViewer( Host.Decls.FindMaterial( x.Material ) ) ).ToList() : mesh.Surfaces;
		meshes.Add( surfaces, names => skins.Find( path, names ) );
		AddAnimations( builder, mesh );
		AddFigure( builder, mesh );
		var model = builder.Create();
		Dependencies.Keep( model, meshes.Materials );
		return model;
	}

	/// <summary>An animation that fits a skeleton, or null if there's none.</summary>
	Md5Anim ReadAnimation( string animation, Md5Mesh mesh ) => Host.ReadAnimation( animation, mesh );

	void AddAnimations( ModelBuilder builder, Md5Mesh mesh )
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var added = new HashSet<string>();
		var sequences = new Dictionary<string, string>();
		// Those that have the most are what it's mostly for.
		foreach ( var (decl, animations) in decls.Select( x => (x, Host.Decls.Resolve( x ).Animations) ).OrderByDescending( x => x.Animations.Count ) )
		{
			foreach ( var (name, paths) in animations )
			{
				// Others are the same, under another name.
				if ( name == FigurePose || name == "ik_pose" )
					continue;

				for ( int i = 0; i < paths.Count; i++ )
				{
					if ( !added.Add( paths[i] ) || ReadAnimation( paths[i], mesh ) is not { } animation )
						continue;

					var unique = paths.Count > 1 ? $"{name}_{i + 1}" : name;
					if ( !names.Add( unique ) && !names.Add( unique = $"{decl.Name}_{unique}" ) )
						continue;
					sequences[paths[i]] = unique;

					// The game moves whatever is animated by its origin, other than in scripted scenes.
					bool isScene = paths[i].Contains( "/cinematics/" );
					var sequence = builder.AddAnimation( unique, animation.FrameRate ).WithLooping( loopingNames.Any( x => name.Contains( x, StringComparison.OrdinalIgnoreCase ) ) );
					for ( int frame = 0; frame < animation.FrameCount; frame++ )
					{
						var pose = animation.ReadFrame( frame );
						if ( !isScene ) pose[0].Position = Vector3.Zero;
						sequence.AddFrame( pose.AsSpan() );
					}
				}
			}
		}
		Host.SetSequences( path, sequences );
	}

	void AddFigure( ModelBuilder builder, Md5Mesh mesh )
	{
		var figure = Host.Decls.Figures.GetValueOrDefault( actorFigure.Figure ?? "" )
			?? Host.Decls.Figures.Values.FirstOrDefault( x => decls.Any( y => y.Name == x.Model ) );
		if ( figure is null )
		{
			if ( isActor )
				AddMeshHitboxes( builder, mesh );
			return;
		}

		// Bodies are told by where joints are in a pose of their own.
		var decl = actorFigure.Model ?? decls.First( x => x.Name == figure.Model );
		var posePath = Host.Decls.Resolve( decl ).Animations.Where( x => x.Name == FigurePose ).SelectMany( x => x.Paths ).FirstOrDefault();
		var bind = mesh.Joints.Select( x => x.Pose ).ToArray();
		var pose = posePath is not null && ReadAnimation( posePath, mesh ) is { } animation ? Md5Anim.ToModel( animation.ReadFrame( 0 ), x => mesh.Joints[x].Parent ) : bind;

		var indices = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < mesh.Joints.Count; i++ )
			indices.TryAdd( mesh.Joints[i].Name, i );
		Vector3? Find( string joint ) => indices.TryGetValue( joint, out int index ) ? pose[index].Position : null;

		var hitboxes = builder.AddHitboxSet();
		var bodies = new Dictionary<string, (int Body, int Joint)>( StringComparer.OrdinalIgnoreCase );
		var parts = new List<(FigureBody Body, int Joint, Vector3[] Points, float Mass)>();
		foreach ( var body in figure.Bodies )
		{
			if ( body.Joint is null || !indices.TryGetValue( body.Joint, out int joint ) || parts.Any( x => x.Joint == joint ) )
				continue;
			var bodyPose = pose[joint];
			var points = body.BuildHull( Find ).Select( x => bodyPose.PointToLocal( x ) ).ToArray();
			if ( points.Length < 4 )
				continue;
			bodies[body.Name] = (parts.Count, joint);
			parts.Add( (body, joint, points, body.Density * BBox.FromPoints( points ).Volume) );
		}

		float total = parts.Sum( x => x.Mass );
		float scale = figure.TotalMass > 0 && total > 0 ? figure.TotalMass / total : 1;
		var (surfaces, mostly) = BodySurfaces( mesh, parts.Select( x => x.Joint ).ToHashSet() );
		foreach ( var (body, joint, points, mass) in parts )
		{
			var name = mesh.Joints[joint].Name;
			var surface = surfaces.GetValueOrDefault( joint, mostly );
			// The engine scales what holds bodies together by how far apart they are here. Joints that no vertex uses can be
			// anywhere in a mesh (most of zmaint.md5mesh's arms are at its origin), so the figure's own pose it is.
			builder.AddBody( mass * scale, Surface.FindByName( surface ), name ).SetBindPose( pose[joint] ).AddHull( points );
			var hitbox = hitboxes.AddBox( body.Name, name, BBox.FromPoints( points ) ).WithSurface( surface );
			if ( body.Name.Contains( "head", StringComparison.OrdinalIgnoreCase ) ) hitbox.AddTag( "head" );
		}

		foreach ( var constraint in figure.Constraints )
		{
			if ( constraint.Body1 is null || constraint.Body2 is null || !bodies.TryGetValue( constraint.Body1, out var first ) || !bodies.TryGetValue( constraint.Body2, out var second ) )
				continue;

			var anchor = constraint.Anchor.ToPosition( Find );
			Transform In( int joint, Rotation rotation )
			{
				var local = pose[joint].ToLocal( new Transform( anchor, rotation ) );
				return local.WithRotation( local.Rotation.Normal );
			}

			switch ( constraint.Type )
			{
				case FigureJoint.Hinge:
				{
					// Angles are clockwise, and twists are around Z.
					var rotation = Facing( -constraint.Axis.ToDirection( Find ) );
					var hinge = builder.AddHingeJoint( first.Body, second.Body, In( first.Joint, rotation ), In( second.Joint, rotation ) );
					if ( constraint.LimitAngles is [var middle, var range, var shaft] )
						hinge.WithTwistLimit( middle - range / 2 - shaft, middle + range / 2 - shaft );
					break;
				}
				case FigureJoint.Universal or FigureJoint.BallAndSocket:
				{
					bool hasLimit = constraint.LimitAngles.Length > 0;
					var limit = hasLimit ? constraint.LimitAxis.ToDirection( Find ) : Vector3.Up;
					var shaft = constraint.HasShaft ? constraint.Shaft.ToDirection( Find ) : limit;
					var rotation = Facing( shaft );
					var ball = builder.AddBallJoint( first.Body, second.Body, In( first.Joint, rotation ), In( second.Joint, Rotation.FromToRotation( shaft, limit ) * rotation ) );
					if ( hasLimit )
						ball.WithSwingLimit( Math.Min( constraint.LimitAngles.Max() / 2, MaxSwing ) );
					if ( constraint.Type == FigureJoint.Universal )
						ball.WithTwistLimit( -Twist, Twist );
					break;
				}
				case FigureJoint.Fixed:
					builder.AddFixedJoint( first.Body, second.Body, In( first.Joint, Rotation.Identity ), In( second.Joint, Rotation.Identity ) );
					break;
			}
		}

		// A rotation that has Z pointing somewhere.
		static Rotation Facing( Vector3 up ) => Rotation.FromToRotation( Vector3.Up, up );
	}

	/// <summary>
	/// What's hit of an actor without a figure: the game's shots meet the drawn mesh wherever its animation has it, which is
	/// far from the box it stands with for the Maledict (dhewm3: its origin stays 1000 units under it as it flies). Here each
	/// joint has a box round the vertices that it moves the most.
	/// </summary>
	void AddMeshHitboxes( ModelBuilder builder, Md5Mesh mesh )
	{
		var points = new Dictionary<int, List<Vector3>>();
		foreach ( var surface in mesh.Surfaces )
		{
			if ( surface.Weights is null || Host.Decls.FindMaterial( surface.Material ) is not { IsInvisible: false } )
				continue;
			for ( int i = 0; i < surface.Positions.Length; i++ )
			{
				if ( surface.Weights[i].Length == 0 )
					continue;
				int joint = surface.Weights[i].MaxBy( x => x.Weight ).Joint;
				if ( !points.TryGetValue( joint, out var moved ) )
					points[joint] = moved = [];
				moved.Add( mesh.Joints[joint].Pose.PointToLocal( surface.Positions[i] ) );
			}
		}
		if ( points.Count == 0 )
			return;
		var hitboxes = builder.AddHitboxSet();
		var (surfaces, mostly) = BodySurfaces( mesh, points.Keys.ToHashSet() );
		foreach ( var (joint, moved) in points )
		{
			var name = mesh.Joints[joint].Name;
			hitboxes.AddBox( name, name, BBox.FromPoints( moved ) ).WithSurface( surfaces.GetValueOrDefault( joint, mostly ) );
		}
	}

	/// <summary>
	/// What each body is mostly made of, by the materials of the triangles that it moves, and what the whole model is
	/// mostly made of for those that move none. A triangle goes with the joint that moves its first corner the most, or
	/// the nearest joint above it that has a body.
	/// </summary>
	/// <param name="bodies">The joints that have bodies.</param>
	(Dictionary<int, string> Surfaces, string Mostly) BodySurfaces( Md5Mesh mesh, HashSet<int> bodies )
	{
		var counts = new Dictionary<(int Joint, string Surface), int>();
		foreach ( var surface in mesh.Surfaces )
		{
			// Those that aren't seen, such as shadows, aren't anything that's hit.
			if ( surface.Weights is null || Host.Decls.FindMaterial( surface.Material ) is not { IsInvisible: false } decl )
				continue;
			var type = SurfaceTypes.For( decl, isActor );
			for ( int i = 0; i < surface.Indices.Length; i += 3 )
			{
				var weights = surface.Weights[surface.Indices[i]];
				if ( weights.Length == 0 )
					continue;
				int joint = weights.MaxBy( x => x.Weight ).Joint;
				while ( joint >= 0 && !bodies.Contains( joint ) )
					joint = mesh.Joints[joint].Parent;
				counts[(joint, type)] = counts.GetValueOrDefault( (joint, type) ) + 1;
			}
		}

		var mostly = counts.GroupBy( x => x.Key.Surface ).MaxBy( x => x.Sum( y => y.Value ) )?.Key ?? SurfaceTypes.For( null, isActor );
		var surfaces = counts.Where( x => x.Key.Joint >= 0 ).GroupBy( x => x.Key.Joint ).ToDictionary( x => x.Key, x => x.MaxBy( y => y.Value ).Key.Surface );
		return (surfaces, mostly);
	}
}
