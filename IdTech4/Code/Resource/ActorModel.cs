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

		/// <summary>The channels that have joints; none are masked on a head, whose animations play on all of it.</summary>
		public List<(int Channel, bool IsMasked)> Channels;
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
	public Md5Mesh Mesh => rig.Mesh;

	/// <summary>The channel that has the root joint, whose animations move whoever plays them.</summary>
	public int RootChannel => rig.RootChannel;

	readonly Dictionary<ActorClip, Vector3> launchOffsets = [];

	/// <summary>
	/// Where an animation launches its first missile, from the origin of who plays it: the joint of its first
	/// <c>launch_missile</c> in that frame, or the origin for one that launches none (0x100b8330).
	/// </summary>
	internal Vector3 LaunchOffset( IdTech4Mount game, ActorClip clip )
	{
		if ( launchOffsets.TryGetValue( clip, out var offset ) )
			return offset;
		var launch = clip.Animation.Commands.Where( x => x.Command == "launch_missile" ).OrderBy( x => x.Frame ).FirstOrDefault();
		if ( launch is { Arguments: [var joint, ..] } && JointIn( game, clip, joint, launch.Frame - 1 ) is { } at )
			offset = at;
		return launchOffsets[clip] = offset;
	}

	/// <summary>Where a joint is from the origin of what's drawn with the model as an animation begins, or null without such a joint or animation.</summary>
	internal Vector3? JointIn( IdTech4Mount game, string animation, string joint ) =>
		Clips.FirstOrDefault( x => x.Animation.BaseName.Equals( animation, StringComparison.OrdinalIgnoreCase ) ) is { } clip ? JointIn( game, clip, joint, 0 ) : null;

	Vector3? JointIn( IdTech4Mount game, ActorClip clip, string joint, int frame )
	{
		var joints = rig.Mesh.Joints;
		int at = 0;
		while ( at < joints.Count && !joints[at].Name.Equals( joint, StringComparison.OrdinalIgnoreCase ) )
			at++;
		if ( at == joints.Count || game.ReadAnimation( clip.Animation.Path, rig.Mesh ) is not { } read )
			return null;
		var pose = read.ReadFrame( Math.Clamp( frame, 0, read.FrameCount - 1 ) );
		pose[0].Position = Vector3.Zero;
		return Md5Anim.ToModel( pose, x => joints[x].Parent )[at].Position + rig.Offset;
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

	/// <summary>The vertices that each joint moves the most, from that joint.</summary>
	static (int Joint, Vector3[] Vertices)[] MovedVertices( Md5Mesh mesh ) => mesh.Surfaces
		.SelectMany( x => x.Positions.Zip( x.Weights ) )
		.Where( x => x.Second.Length > 0 )
		.Select( x => (x.Second.MaxBy( y => y.Weight ).Joint, Position: x.First) )
		.GroupBy( x => x.Joint, x => mesh.Joints[x.Joint].Pose.PointToLocal( x.Position ) )
		.Select( x => (x.Key, x.ToArray()) ).ToArray();

	ActorModel( Rig rig ) => this.rig = rig;

	/// <summary>
	/// A model declaration as what animates it, made the first time, or null if there's no such model with a skeleton.
	/// </summary>
	/// <param name="game">The mount.</param>
	/// <param name="name">The name of the declaration.</param>
	/// <param name="isHead">Whether it's a head that's joined to a body: its animations play on all of it.</param>
	/// <param name="offset">Where the model is from the origin of what's drawn with it (<c>offsetModel</c>), besides the declaration's own <c>offset</c>.</param>
	public static ActorModel Find( IdTech4Mount game, string name, bool isHead, Vector3 offset = default )
	{
		if ( game?.Decls is not { } decls || name is null || !decls.Models.TryGetValue( name.ToLowerInvariant(), out var decl ) )
			return null;
		var cache = game.Actors;
		var modelName = $"{name}|{offset}{(isHead ? "|head" : "")}";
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
			var rigName = $"{path}|{string.Join( '|', channels.Select( x => $"{x.Channel} {x.Joints}" ) )}|{offset}{(isHead ? "|head" : "")}";
			if ( !cache.Rigs.TryGetValue( rigName, out var weakRig ) || !weakRig.TryGetTarget( out var rig ) )
				cache.Rigs[rigName] = new( rig = ReadRig( game, path, channels, isHead, offset ) );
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

	static Rig ReadRig( IdTech4Mount game, string path, IReadOnlyList<(string Channel, string Joints)> channels, bool isHead, Vector3 offset )
	{
		var mesh = new Md5Mesh( game.Files.ReadText( path ) );
		var skeleton = Skeleton.Builder;
		foreach ( var joint in mesh.Joints )
		{
			var parent = joint.Parent < 0 ? null : mesh.Joints[joint.Parent];
			skeleton.AddBone( joint.Name, parent is null ? joint.Pose.Add( offset, false ) : parent.Pose.ToLocal( joint.Pose ), parent?.Name );
		}

		// A joint belongs to the first channel that names it (0x100d6c46 warns of the others).
		var masked = new List<(int Channel, bool IsMasked)>();
		if ( isHead )
			masked.Add( (ActorAnimator.All, false) );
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
			masked.Add( (number, true) );
		}
		return new Rig { Mesh = mesh, Offset = offset, Skeleton = skeleton.Create( $"{game.Ident}/{path}|{offset}.skeleton" ), Channels = masked.OrderBy( x => x.Channel ).ToList(), RootChannel = root };
	}

	void Build( IdTech4Mount game, string name, IReadOnlyList<ActorAnimation> animations )
	{
		var clips = new List<ActorClip>();
		var played = new List<Clip>();
		foreach ( var animation in animations )
		{
			// The root joint of one that turns is kept from turning, so it isn't the same as another model's without that.
			var key = animation.Flags.HasFlag( AnimationFlags.Turns ) ? $"{animation.Path}#turns" : animation.Path;
			if ( !rig.Clips.TryGetValue( key, out var made ) )
			{
				if ( game.ReadAnimation( animation.Path, rig.Mesh ) is not { } read )
					continue;
				rig.Clips[key] = made = MakeClip( $"{game.Ident}/{key}|{rig.Offset}.clip", animation, read );
			}
			clips.Add( new ActorClip( animation, made.Frames, made.Rate, made.Origins ) { Turn = TurnOf( animation.Path ), FarTurn = TurnOf( animation.FarPath ) } );
			played.Add( made.Clip );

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
		Clips = clips;
		Graph = MakeGraph( $"{game.Ident}/{name}.actor", played );
	}

	(Clip, int, float, Vector3[]) MakeClip( string name, ActorAnimation animation, Md5Anim read )
	{
		// The game takes away how far the root joint has gone, which moves whoever is animated instead (0x100d0a46), other
		// than in scripted scenes, and how far one that turns has turned it.
		bool isScene = animation.Path.Contains( "/cinematics/" );
		var origins = new Vector3[read.FrameCount];
		var clip = new ClipBuilder { Skeleton = rig.Skeleton, FrameRate = read.FrameRate };
		for ( int i = 0; i < read.FrameCount; i++ )
		{
			var pose = read.ReadFrame( i );
			origins[i] = pose[0].Position;
			pose[0].Position = isScene ? pose[0].Position + rig.Offset : rig.Offset;
			if ( animation.Flags.HasFlag( AnimationFlags.Turns ) )
				pose[0].Rotation = rig.Mesh.Joints[0].Pose.Rotation;
			clip.AddFrame( pose );
			// One frame alone has no length to be anywhere in.
			if ( read.FrameCount == 1 )
				clip.AddFrame( pose );
		}
		return (clip.Create( name ), read.FrameCount, read.FrameRate, origins);
	}

	Graph MakeGraph( string name, List<Clip> clips )
	{
		if ( clips.Count == 0 || rig.Channels.Count == 0 )
			throw new InvalidDataException( "it has no animations or no channels" );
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
			all.AddLayer( pose, new GraphBuilder.LayerSettings { Weight = parameters[layer.On], BoneMask = rig.Channels[i].IsMasked ? b.BoneMask( channelNames[layer.Channel] ) : null } );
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
			Set( layer.On, isOn ? 1 : 0 );
			Set( layer.Newest, Place( channel.Newest, now ) );
			Set( layer.Older, Place( channel.Older, now ) );
			Set( layer.Oldest, Place( channel.Oldest, now ) );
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

	float Place( in ActorBlend blend, int now ) => blend.Clip > 0 && blend.Clip <= Clips.Count
		? blend.Clip - 1 + MathF.Min( Clips[blend.Clip - 1].FractionAt( now - blend.Start, blend.End < 0 ), LastFraction ) : 0;
}
