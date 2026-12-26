using IdTech4.Actors;
using IdTech4.Formats;
using Sandbox.Animation;

namespace IdTech4;

/// <summary>
/// What a character's or monster's model is animated with: the animations its declaration names, and an animation graph
/// that poses a skeleton from what's on each channel (<see cref="ActorAnimator"/>).
/// </summary>
/// <remarks>
/// The graph is the game's pose (idAnimator's CreateFrame, base gamex86.dll 0x100d4090): each channel mixes its three
/// animations and has its own joints; nothing on a channel leaves them as they are in the mesh. It only reads
/// parameters, so posing costs the engine's own animation update. Models with the same mesh and channels share a skeleton
/// and its animations. All of it lasts as long as something is animated by it.
/// </remarks>
sealed class ActorModel
{
	/// <summary>
	/// A parameter that says which animation and how far into it (0 to 1) is the animation's place plus the fraction, which
	/// therefore has to stay below 1.
	/// </summary>
	const float LastFraction = 0.9995f;

	/// <summary>The channels' names in the declarations, by <see cref="ActorAnimator"/>'s numbers.</summary>
	static readonly string[] channelNames = ["all", "torso", "legs", "head", "eyelids"];

	static readonly Sandbox.Diagnostics.ProfileScope ScopeBuild = new( "ActorModel.Build" );

	/// <summary>A mesh's joints with the masks of its channels, and the animations that were read for it.</summary>
	sealed class Rig
	{
		public Md5Mesh Mesh;
		public Skeleton Skeleton;

		/// <summary>Where the model is from the origin of what's drawn with it.</summary>
		public Vector3 Offset;

		/// <summary>See <see cref="PlaceRoot"/>.</summary>
		public bool KeepsPlace;

		/// <summary>The channels that have joints, and which; null is for a head, whose animations play on all of it.</summary>
		public List<(int Channel, HashSet<int> Joints)> Channels;
		public int RootChannel;
		public readonly Dictionary<string, (Clip Clip, int Frames, float Rate, Vector3[] Origins)> Clips = new( StringComparer.OrdinalIgnoreCase );

		/// <summary>See <see cref="MovedVertices"/>; made once something is hit.</summary>
		public (int Joint, Vector3[] Vertices)[] Moved;
	}

	/// <summary>What one mount has made that's still used.</summary>
	internal sealed class Cache
	{
		internal readonly Dictionary<string, WeakReference<ActorModel>> Models = new( StringComparer.OrdinalIgnoreCase );
		internal readonly Dictionary<string, WeakReference<object>> Rigs = new( StringComparer.OrdinalIgnoreCase );
	}

	/// <summary>The parameters of one channel of the graph.</summary>
	sealed record Layer( int Channel, string On, string Newest, string Older, string Oldest, string OlderShare, string OldestShare );

	readonly Rig rig;
	readonly List<Layer> layers = [];

	/// <summary>How many parameters the graph has, for who keeps what they were last set to (see <see cref="Pose"/>).</summary>
	public int ParameterCount => layers.Count * 6;

	public Graph Graph { get; private set; }
	public IReadOnlyList<ActorClip> Clips { get; private set; }

	/// <summary>The engine's animations of <see cref="Clips"/>, and after them those that are mixed into some of them.</summary>
	IReadOnlyList<Clip> played;

	/// <summary>Where in <see cref="played"/> the other files of an animation are that has more than one, by its number.</summary>
	readonly Dictionary<int, int[]> sides = [];

	public Md5Mesh Mesh => rig.Mesh;

	/// <summary>The channel that has the root joint, whose animations move whoever plays them.</summary>
	public int RootChannel => rig.RootChannel;

	readonly Dictionary<int, Vector3> launchOffsets = [];

	/// <summary>
	/// Where an animation launches its first missile, from the origin of who plays it: the joint of its first
	/// <c>launch_missile</c> in that frame, or the origin for one that launches none (0x100b8330).
	/// </summary>
	internal Vector3 LaunchOffset( int clip )
	{
		if ( launchOffsets.TryGetValue( clip, out var offset ) )
			return offset;
		var launch = Clips[clip - 1].Animation.Commands.Where( x => x.Command == "launch_missile" ).OrderBy( x => x.Frame ).FirstOrDefault();
		if ( launch is { Arguments: [var joint, ..] } && JointIn( clip, joint, launch.Frame - 1 ) is { } at )
			offset = at;
		return launchOffsets[clip] = offset;
	}

	/// <summary>Where a joint is from the origin of what's drawn with the model as an animation begins, or null without such a joint or animation.</summary>
	internal Vector3? JointIn( string animation, string joint )
	{
		for ( int i = 0; i < Clips.Count; i++ )
			if ( Clips[i].Animation.BaseName.Equals( animation, StringComparison.OrdinalIgnoreCase ) )
				return JointIn( i + 1, joint, 0 );
		return null;
	}

	Vector3? JointIn( int clip, string joint, int frame )
	{
		if ( ChainTo( joint ) is not { } chain )
			return null;
		int last = Clips[clip - 1].Frames - 1;
		float cycle = last > 0 ? Math.Clamp( frame, 0, last ) / (float)last : 0;
		var at = played[clip - 1].GetLocalTransform( cycle, chain[0] );
		at.Position = rig.Offset;
		foreach ( int next in chain.Skip( 1 ) )
			at = at.ToWorld( played[clip - 1].GetLocalTransform( cycle, next ) );
		return at.Position;
	}

	/// <summary>The joints from the root down to one that was asked for, by its name; null for one that isn't there.</summary>
	readonly Dictionary<string, int[]> chains = new( StringComparer.OrdinalIgnoreCase );

	int[] ChainTo( string name )
	{
		if ( chains.TryGetValue( name, out var chain ) )
			return chain;
		var joints = rig.Mesh.Joints;
		var up = new List<int>();
		for ( int i = joints.ToList().FindIndex( x => x.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) ); i >= 0; i = joints[i].Parent )
			up.Add( i );
		up.Reverse();
		return chains[name] = up.Count > 0 ? [.. up] : null;
	}

	/// <summary>
	/// Where a joint is from the origin of what's drawn with the model as the channels have it at a time, worked out here: the
	/// drawn pose is only known for the last time that was drawn. Null without such a joint.
	/// </summary>
	public Transform? PoseJoint( ActorChannel[] channels, int now, string name )
	{
		if ( ChainTo( name ) is not { } chain )
			return null;
		var joints = rig.Mesh.Joints;
		var at = global::Transform.Zero;
		foreach ( int joint in chain )
		{
			var parent = joints[joint].Parent;
			var local = parent < 0 ? joints[joint].Pose.Add( rig.Offset, false ) : joints[parent].Pose.ToLocal( joints[joint].Pose );
			// As the graph mixes them (MakeGraph)
			foreach ( var (channel, mask) in rig.Channels )
			{
				if ( mask is not null && !mask.Contains( joint ) || !ActorAnimator.Weigh( channels[channel], now, out float older, out float oldest ) )
					continue;
				var pose = Sample( channels[channel].Newest, joint ) ?? local;
				if ( older > 0 && Sample( channels[channel].Older, joint ) is { } second )
					pose = global::Transform.Lerp( pose, second, older, true );
				if ( oldest > 0 && Sample( channels[channel].Oldest, joint ) is { } third )
					pose = global::Transform.Lerp( pose, third, oldest, true );
				local = pose;
			}
			at = at.ToWorld( local );
		}
		return at;

		Transform? Sample( in ActorBlend blend, int joint ) =>
			blend.Clip <= 0 || blend.Clip > Clips.Count ? null
				: played[blend.Clip - 1].GetLocalTransform( Clips[blend.Clip - 1].FractionAt( now - blend.Start, blend.End < 0 ), joint );
	}

	/// <summary>Where a joint is from the origin of what's drawn with the model, as the mesh has it, or null if there's none of that name.</summary>
	public Transform? JointOf( string name )
	{
		foreach ( var joint in rig.Mesh.Joints )
			if ( joint.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) )
				return joint.Pose.Add( rig.Offset, false );
		return null;
	}

	/// <summary>
	/// The joint that moves the mesh the most where something as it's posed now is touched: the vertex nearest to a point says
	/// it, of those moved by a joint or what's under it (all of them for null). Null if none are.
	/// </summary>
	public string JointAt( SkinnedModelRenderer renderer, Vector3 point, string under )
	{
		var joints = rig.Mesh.Joints;
		int top = -1;
		if ( under is not null )
			for ( int i = 0; i < joints.Count && top < 0; i++ )
				if ( joints[i].Name.Equals( under, StringComparison.OrdinalIgnoreCase ) )
					top = i;
		string nearest = null;
		float distance = float.MaxValue;
		foreach ( var (joint, vertices) in rig.Moved ??= MovedVertices( rig.Mesh ) )
		{
			int parent = joint;
			while ( parent >= 0 && parent != top )
				parent = joints[parent].Parent;
			if ( parent != top || !renderer.TryGetBoneTransform( joints[joint].Name, out var at ) )
				continue;
			var local = at.PointToLocal( point );
			foreach ( var vertex in vertices )
			{
				float d = vertex.DistanceSquared( local );
				if ( d >= distance )
					continue;
				distance = d;
				nearest = joints[joint].Name;
			}
		}
		return nearest;
	}

	/// <summary>
	/// The joint that moves the mesh the most where a line first meets it as it's posed now, or null if it misses. For what
	/// has no bodies of its own to hit: the game's shots meet the drawn mesh.
	/// </summary>
	public string JointAlong( SkinnedModelRenderer renderer, Vector3 from, Vector3 direction )
	{
		var joints = rig.Mesh.Joints;
		var places = new Transform[joints.Count];
		for ( int i = 0; i < places.Length; i++ )
			if ( !renderer.TryGetBoneTransform( joints[i].Name, out places[i] ) )
				return null;
		int nearest = -1;
		float distance = float.MaxValue;
		var posed = new List<Vector3>();
		foreach ( var surface in rig.Mesh.Surfaces )
		{
			posed.Clear();
			for ( int i = 0; i < surface.Positions.Length; i++ )
			{
				var at = Vector3.Zero;
				foreach ( var (joint, weight) in surface.Weights[i] )
					at += places[joint].PointToWorld( joints[joint].Pose.PointToLocal( surface.Positions[i] ) ) * weight;
				posed.Add( at );
			}
			for ( int i = 0; i < surface.Indices.Length; i += 3 )
			{
				var (a, b, c) = (posed[surface.Indices[i]], posed[surface.Indices[i + 1]], posed[surface.Indices[i + 2]]);
				var (ab, ac) = (b - a, c - a);
				var across = Vector3.Cross( direction, ac );
				float size = Vector3.Dot( ab, across );
				if ( MathF.Abs( size ) < 1e-6f )
					continue;
				var toStart = from - a;
				float u = Vector3.Dot( toStart, across ) / size;
				var side = Vector3.Cross( toStart, ab );
				float v = Vector3.Dot( direction, side ) / size;
				float along = Vector3.Dot( ac, side ) / size;
				if ( u < 0 || v < 0 || u + v > 1 || along < 0 || along >= distance )
					continue;
				distance = along;
				int corner = u > v && u > 1 - u - v ? 1 : v > 1 - u - v ? 2 : 0;
				nearest = surface.Weights[surface.Indices[i + corner]].MaxBy( x => x.Weight ).Joint;
			}
		}
		return nearest < 0 ? null : joints[nearest].Name;
	}

	/// <summary>The vertices that each joint moves the most, from that joint.</summary>
	static (int Joint, Vector3[] Vertices)[] MovedVertices( Md5Mesh mesh ) => mesh.Surfaces
		.SelectMany( x => x.Positions.Zip( x.Weights ) )
		.Where( x => x.Second.Length > 0 )
		.Select( x => (x.Second.MaxBy( y => y.Weight ).Joint, Position: x.First) )
		.GroupBy( x => x.Joint, x => mesh.Joints[x.Joint].Pose.PointToLocal( x.Position ) )
		.Select( x => (x.Key, x.ToArray()) ).ToArray();

	/// <summary>What stands for the mesh of an actor whose model has no skeleton.</summary>
	internal static Md5Mesh NoSkeleton { get; } = new( "MD5Version 10 commandline \"\" numJoints 0 numMeshes 0 joints { }" );

	ActorModel( Rig rig ) => this.rig = rig;

	/// <summary>
	/// A model declaration as what animates it, made the first time, or null if there's no such model with a skeleton. A
	/// model file, as the guardian's spawner has, gives one with nothing to animate.
	/// </summary>
	/// <param name="game">The mount.</param>
	/// <param name="name">The name of the declaration, or a model file.</param>
	/// <param name="isHead">Whether it's a head that's joined to a body: its animations play on all of it.</param>
	/// <param name="offset">Where the model is from the origin of what's drawn with it (<c>offsetModel</c>), besides the declaration's own <c>offset</c>.</param>
	/// <param name="keepsPlace">Whether it stays where it is while the animations of scripted scenes move its model: a head, or one that only plays such (<c>num_cinematics</c>).</param>
	public static ActorModel Find( IdTech4Mount game, string name, bool isHead, Vector3 offset = default, bool keepsPlace = false )
	{
		keepsPlace |= isHead;
		if ( !isHead && System.IO.Path.HasExtension( name ) )
			return new ActorModel( new Rig { Mesh = NoSkeleton, Channels = [] } ) { Clips = [], played = [] };
		if ( game?.Decls is not { } decls || name is null || !decls.Models.TryGetValue( name.ToLowerInvariant(), out var decl ) )
			return null;
		var cache = game.Actors;
		var kind = isHead ? "|head" : keepsPlace ? "|scenes" : "";
		var modelName = $"{name}|{offset}{kind}";
		if ( cache.Models.TryGetValue( modelName, out var weak ) && weak.TryGetTarget( out var known ) && known.Graph is { IsError: false } )
			return known;
		var resolved = decls.Resolve( decl );
		if ( resolved.Mesh is not { } path || !game.Files.Has( path ) )
			return null;
		offset += resolved.Offset;
		using var _ = ScopeBuild.Start();
		try
		{
			var (animations, channels) = decls.ResolveActor( decl );
			var rigName = $"{path}|{string.Join( '|', channels.Select( x => $"{x.Channel} {x.Joints}" ) )}|{offset}{kind}";
			if ( !cache.Rigs.TryGetValue( rigName, out var weakRig ) || !weakRig.TryGetTarget( out var rig ) )
				cache.Rigs[rigName] = new( rig = ReadRig( game, path, channels, isHead, offset, keepsPlace ) );
			var model = new ActorModel( (Rig)rig );
			model.Build( game, modelName, animations );
			cache.Models[modelName] = new( model );
			return model;
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException )
		{
			Log.Warning( $"Doom 3: {name} isn't animated: {ex.Message}" );
			return null;
		}
	}

	static Rig ReadRig( IdTech4Mount game, string path, IReadOnlyList<(string Channel, string Joints)> channels, bool isHead, Vector3 offset, bool keepsPlace )
	{
		var mesh = new Md5Mesh( game.Files.ReadText( path ) );
		var skeleton = Skeleton.Builder;
		foreach ( var joint in mesh.Joints )
		{
			var parent = joint.Parent < 0 ? null : mesh.Joints[joint.Parent];
			skeleton.AddBone( joint.Name, parent is null ? joint.Pose.Add( offset, false ) : parent.Pose.ToLocal( joint.Pose ), parent?.Name );
		}

		// A joint belongs to the first channel that names it (0x100d6c46 warns of the others).
		var masks = new List<(int Channel, HashSet<int> Joints)>();
		if ( isHead )
			masks.Add( (ActorAnimator.All, null) );
		var taken = new HashSet<int>();
		int root = ActorAnimator.All;
		foreach ( var (channel, list) in channels )
		{
			int number = Array.FindIndex( channelNames, x => x.Equals( channel, StringComparison.OrdinalIgnoreCase ) );
			var mine = JointList.Read( list, mesh.Joints ).Where( taken.Add ).ToHashSet();
			if ( number <= 0 || mine.Count == 0 || isHead && number != ActorAnimator.Eyelids )
				continue;
			if ( mine.Contains( 0 ) )
				root = number;
			// Every joint has to be named, as one that isn't takes its weight from those around it.
			skeleton.AddBoneMask( channelNames[number], Enumerable.Range( 0, mesh.Joints.Count ).ToDictionary( x => mesh.Joints[x].Name, x => mine.Contains( x ) ? 1f : 0f ) );
			masks.Add( (number, mine) );
		}
		return new Rig { Mesh = mesh, Offset = offset, KeepsPlace = keepsPlace, Skeleton = skeleton.Create( $"{game.Ident}/{path}|{offset}.skeleton" ), Channels = masks.OrderBy( x => x.Channel ).ToList(), RootChannel = root };
	}

	void Build( IdTech4Mount game, string name, IReadOnlyList<ActorAnimation> animations )
	{
		var clips = new List<ActorClip>();
		var engine = new List<Clip>();
		var sided = new List<(int Clip, ActorAnimation Animation, IReadOnlyList<string> Paths)>();
		foreach ( var animation in animations )
		{
			// The root joint of one that turns is kept from turning, so it isn't the same as another model's without that.
			var key = animation.Flags.HasFlag( AnimationFlags.Turns ) ? $"{animation.Path}#turns" : animation.Path;
			if ( !rig.Clips.TryGetValue( key, out var made ) )
			{
				if ( game.ReadAnimation( animation.Path, rig.Mesh ) is not { } read )
					continue;
				rig.Clips[key] = made = MakeClip( $"{game.Ident}/{key}|{rig.Offset}{(rig.KeepsPlace ? "|scenes" : "")}.clip", animation, read );
			}
			clips.Add( new ActorClip( animation, made.Frames, made.Rate, made.Origins ) { Turn = TurnOf( animation.Path ), FarTurn = TurnOf( animation.FarPath ) } );
			engine.Add( made.Clip );
			if ( animation.SidePaths is { } others )
				sided.Add( (clips.Count, animation, others) );

			// Which way the root joint has turned from its first frame, in degrees; null for one that doesn't turn who plays it.
			float[] TurnOf( string path )
			{
				if ( path is null || !animation.Flags.HasFlag( AnimationFlags.Turns ) || game.ReadAnimation( path, rig.Mesh ) is not { } read )
					return null;
				var first = read.ReadFrame( 0 )[0].Rotation;
				var turn = new float[read.FrameCount];
				for ( int i = 1; i < turn.Length; i++ )
				{
					float yaw = (read.ReadFrame( i )[0].Rotation * first.Inverse).Yaw();
					// Past half a turn it goes on rather than round.
					turn[i] = turn[i - 1] + new Angles( 0, yaw - turn[i - 1], 0 ).Normal.yaw;
				}
				return turn;
			}
		}
		// After all the others, so that those have the same places in the graph as in the list.
		foreach ( var (clip, animation, paths) in sided )
		{
			var places = new List<int>();
			foreach ( var path in paths )
			{
				if ( game.ReadAnimation( path, rig.Mesh ) is not { } read )
					break;
				if ( !rig.Clips.TryGetValue( path, out var made ) )
					rig.Clips[path] = made = MakeClip( $"{game.Ident}/{path}|{rig.Offset}.clip", animation, read );
				places.Add( engine.Count );
				engine.Add( made.Clip );
			}
			sides[clip] = [.. places];
		}
		(Clips, played) = (clips, engine);
		Graph = MakeGraph( $"{game.Ident}/{name}.actor", engine );
	}

	/// <summary>
	/// The game takes away how far the root joint has gone, which moves whoever is animated instead (0x100d0a46), in an
	/// actor's every animation (idAI's spawn has it so, 0x100bd0db), and how far one that turns has turned it. Actors that
	/// only play scripted scenes aren't moved here, so theirs keep it.
	/// </summary>
	void PlaceRoot( Transform[] pose, ActorAnimation animation )
	{
		pose[0].Position = rig.KeepsPlace && animation.Path.Contains( "/cinematics/" ) ? pose[0].Position + rig.Offset : rig.Offset;
		if ( animation.Flags.HasFlag( AnimationFlags.Turns ) )
			pose[0].Rotation = rig.Mesh.Joints[0].Pose.Rotation;
	}

	(Clip, int, float, Vector3[]) MakeClip( string name, ActorAnimation animation, Md5Anim read )
	{
		var origins = new Vector3[read.FrameCount];
		var clip = new ClipBuilder { Skeleton = rig.Skeleton, FrameRate = read.FrameRate };
		for ( int i = 0; i < read.FrameCount; i++ )
		{
			var pose = read.ReadFrame( i );
			origins[i] = pose[0].Position;
			PlaceRoot( pose, animation );
			clip.AddFrame( pose );
			// One frame alone has no length to be anywhere in.
			if ( read.FrameCount == 1 )
				clip.AddFrame( pose );
		}
		return (clip.Create( name ), read.FrameCount, read.FrameRate, origins);
	}

	Graph MakeGraph( string name, List<Clip> clips )
	{
		if ( clips.Count == 0 )
			throw new InvalidDataException( "it has no animations" );
		// Without channels, as a turret is, its animations run but move none of its joints: only what it looks with turns.
		var b = Graph.Builder.WithSkeleton( rig.Skeleton );
		// Every parameter has to be there before anything that reads one.
		var parameters = new Dictionary<string, GraphBuilder.Node>();
		foreach ( var (channel, _) in rig.Channels )
		{
			var prefix = channelNames[channel];
			var layer = new Layer( channel, $"{prefix}_on", $"{prefix}_newest", $"{prefix}_older", $"{prefix}_oldest", $"{prefix}_older_share", $"{prefix}_oldest_share" );
			layers.Add( layer );
			foreach ( var parameter in new[] { layer.On, layer.Newest, layer.Older, layer.Oldest, layer.OlderShare, layer.OldestShare } )
				parameters[parameter] = b.FloatParameter( parameter );
		}

		GraphBuilder.Node Play( string parameter )
		{
			var time = b.Fraction( parameters[parameter] );
			// The engine blends between neighbors: a space of one place has none, and would leave the reference pose.
			if ( clips.Count == 1 )
				return b.TimeControlledClip( clips[0], time );
			var choice = b.BlendSpace( b.Floor( parameters[parameter] ), false );
			for ( int i = 0; i < clips.Count; i++ )
				choice.Add( i, b.TimeControlledClip( clips[i], time ) );
			return choice;
		}

		var all = b.Layers( b.ReferencePose() );
		for ( int i = 0; i < layers.Count; i++ )
		{
			var layer = layers[i];
			var pose = b.Blend( b.Blend( Play( layer.Newest ), Play( layer.Older ), parameters[layer.OlderShare] ), Play( layer.Oldest ), parameters[layer.OldestShare] );
			all.AddLayer( pose, new GraphBuilder.LayerSettings { Weight = parameters[layer.On], BoneMask = rig.Channels[i].Joints is not null ? b.BoneMask( channelNames[layer.Channel] ) : null } );
		}
		return b.Create( all, name );
	}

	/// <summary>
	/// Poses a renderer that has the <see cref="Graph"/> as the channels are at a game time. Only parameters that aren't what
	/// they were last (<paramref name="last"/>, which starts out as NaN) are set.
	/// </summary>
	public void Pose( SkinnedModelRenderer renderer, ActorChannel[] channels, int now, float[] last )
	{
		var parameters = renderer.Animation.Parameters;
		int at = 0;
		foreach ( var layer in layers )
		{
			ref readonly var channel = ref channels[layer.Channel];
			bool isOn = ActorAnimator.Weigh( channel, now, out float older, out float oldest );
			float second = Place( channel.Older, now ), third = Place( channel.Oldest, now );
			// One with another of its files mixed in takes two of the graph's three places, and the oldest does without.
			if ( SideOf( channel.Newest, now ) is { } side )
			{
				if ( older > 0 )
					(third, oldest) = (second, older);
				(second, older) = (side, MathF.Abs( channel.Newest.Side ));
			}
			else if ( older > 0 && SideOf( channel.Older, now ) is { } fading )
			{
				(third, oldest) = (fading, older * MathF.Abs( channel.Older.Side ));
				older = oldest < 1 ? (older - oldest) / (1 - oldest) : 0;
			}
			Set( layer.On, isOn ? 1 : 0 );
			Set( layer.Newest, Place( channel.Newest, now ) );
			Set( layer.Older, second );
			Set( layer.Oldest, third );
			Set( layer.OlderShare, older );
			Set( layer.OldestShare, oldest );
		}

		void Set( string name, float value )
		{
			int index = at++;
			if ( last[index] == value )
				return;
			last[index] = value;
			parameters.TrySet( name, value );
		}
	}

	float Place( in ActorBlend blend, int now ) => blend.Clip > 0 && blend.Clip <= Clips.Count ? blend.Clip - 1 + Fraction( blend, now ) : 0;

	float Fraction( in ActorBlend blend, int now ) => MathF.Min( Clips[blend.Clip - 1].FractionAt( now - blend.Start, blend.End < 0 ), LastFraction );

	/// <summary>The place of the file that's mixed into an animation's first, or null for none.</summary>
	float? SideOf( in ActorBlend blend, int now )
	{
		if ( blend.Side == 0 || !sides.TryGetValue( blend.Clip, out var places ) )
			return null;
		int side = blend.Side > 0 ? 0 : 1;
		return side < places.Length ? places[side] + Fraction( blend, now ) : null;
	}
}
