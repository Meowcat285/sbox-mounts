using IdTech4.Actors;

namespace IdTech4;

// An actor's body: its pose and its head's, what it collides with, and what it stands on.
public sealed partial class Doom3Actor
{
	/// <summary>The game's gravity, in units a second a second, and how long its frames are taken to be.</summary>
	const float Gravity = 1066, FrameSeconds = 0.016f;

	/// <summary>How far above a floor things come to rest, which is where they're spawned too (0x100bdc0e).</summary>
	internal const float FloorGap = 0.25f;

	/// <summary>What it falls past: it's stopped by the world and its things, not by who else is about.</summary>
	static readonly string[] fallsPast = ["trigger", "npc", "player", "ragdoll", "playerclip", ItemPrefabLoader.Tag];

	/// <summary>The joint that a head goes on, unless <c>head_joint</c> says otherwise.</summary>
	const string DefaultHeadJoint = "Shoulders";

	/// <summary>The box that it stands and stops others with.</summary>
	[Property] public BoxCollider Hull { get; set; }

	// ---- Its models, on every machine

	ActorModel bodyModel, headModel;
	ActorAnimator bodyAnimator, headAnimator;
	bool failed;
	float[] bodyParameters, headParameters;

	/// <summary>What's on the channels, as clients know it.</summary>
	ActorChannel[] shownBody, shownHead;

	[Sync( SyncFlags.FromHost )] public ActorChannel WholeChannel { get; private set; }
	[Sync( SyncFlags.FromHost )] public ActorChannel TorsoChannel { get; private set; }
	[Sync( SyncFlags.FromHost )] public ActorChannel LegsChannel { get; private set; }
	[Sync( SyncFlags.FromHost )] public ActorChannel LidsChannel { get; private set; }
	[Sync( SyncFlags.FromHost )] public ActorChannel HeadChannel { get; private set; }

	bool SetUp()
	{
		if ( bodyModel is not null )
			return true;
		if ( failed || Entity is not { } e || e.Game is not { } game || !Renderer.IsValid() )
			return false;
		bodyModel = ActorModel.Find( game, Key( "model" ), false, Doom3EntityEvents.Vector( Key( "offsetModel" ) ), Whole( "num_cinematics" ) > 0 );
		if ( bodyModel is null )
		{
			failed = true;
			return false;
		}
		bodyParameters = Use( bodyModel, Renderer );
		shownBody = new ActorChannel[ActorAnimator.ChannelCount];
		if ( HeadRenderer.IsValid() && (headModel = ActorModel.Find( game, Key( "def_head" ), true )) is not null )
		{
			headParameters = Use( headModel, HeadRenderer );
			shownHead = new ActorChannel[ActorAnimator.ChannelCount];
			SetUpHead();
			// A client who changes level builds it enabled, before it has its head
			Doom3Actors.Get( Scene )?.Add( this );
		}
		// Resurrection of Evil's targets for its turrets hang where they are: a gravityDir of 0 0 0 (d3xp gamex86.dll 0x100d6127).
		hasGravity = Whole( "animate_z" ) == 0 && !(Key( "gravityDir" ) is { } gravity && Doom3EntityEvents.Vector( gravity ).IsNearlyZero());
		pushesWithBody = Whole( "af_push_moveables" ) != 0;
		if ( IsBig = Whole( "big_monster" ) != 0 )
			ApplySolid();
		SetUpLean();
		return true;
	}

	/// <summary>Has it stand as a picture of its prefab shows it, where nothing animates it.</summary>
	internal void Stand( IdTech4Mount game )
	{
		if ( Renderer.Model.AnimationNames.FirstOrDefault( x => x.Equals( "idle", StringComparison.OrdinalIgnoreCase ) ) is { } idle )
			Renderer.Sequence.Name = idle;
		if ( HeadRenderer.IsValid() && ActorModel.Find( game, Key( "model" ), false, Doom3EntityEvents.Vector( Key( "offsetModel" ) ) ) is { } body
			&& body.JointIn( "idle", Key( "head_joint" ) is { Length: > 0 } named ? named : DefaultHeadJoint ) is { } neck )
			HeadRenderer.LocalPosition = neck;
	}

	static float[] Use( ActorModel model, SkinnedModelRenderer renderer )
	{
		renderer.Sequence.Name = null;
		renderer.Animation.Graph = model.Graph;
		renderer.UseAnimGraph = model.Graph is not null;
		var parameters = new float[model.ParameterCount];
		Array.Fill( parameters, float.NaN );
		return parameters;
	}

	/// <summary>Has the clients know what's on the channels, on the host once it has changed.</summary>
	void Publish()
	{
		var body = bodyAnimator.Channels;
		if ( WholeChannel != body[ActorAnimator.All] )
			WholeChannel = body[ActorAnimator.All];
		if ( TorsoChannel != body[ActorAnimator.Torso] )
			TorsoChannel = body[ActorAnimator.Torso];
		if ( LegsChannel != body[ActorAnimator.Legs] )
			LegsChannel = body[ActorAnimator.Legs];
		var lids = (headAnimator ?? bodyAnimator).Channels[ActorAnimator.Eyelids];
		if ( LidsChannel != lids )
			LidsChannel = lids;
		if ( headAnimator is not null && HeadChannel != headAnimator.Channels[ActorAnimator.All] )
			HeadChannel = headAnimator.Channels[ActorAnimator.All];
	}

	bool IsShown => Entity is { IsHidden: false } && !IsDormant;

	/// <summary>
	/// Whether it's dormant and drawn as it stands. A machine that hasn't seen it awake, as a client who joins or one that
	/// has just loaded a save, has to pose it once first: it may be in sight, as from behind a window.
	/// </summary>
	internal bool IsAtRest => IsDormant && (restingFrames >= RestAfter || Entity is not { IsHidden: false });

	/// <summary>How many frames a dormant one's pose takes to be drawn, and what's on its joints to follow.</summary>
	const int RestAfter = 4;
	int restingFrames;
	(ActorChannel, ActorChannel, ActorChannel) posedAs;

	/// <summary>Its pose by the game's clock, on every machine, until it's dead: then its ragdoll has it, or it stays as it is.</summary>
	bool IDoom3Animated.Animate( int time )
	{
		if ( !this.IsValid() || !Active || IsDead || failed )
			return false;
		if ( !SetUp() || Entity is not { IsHidden: false } )
			return true;
		var plays = bodyAnimator?.Channels is { } own ? (own[ActorAnimator.All], own[ActorAnimator.Torso], own[ActorAnimator.Legs]) : (WholeChannel, TorsoChannel, LegsChannel);
		if ( !IsDormant || posedAs != plays )
			restingFrames = 0;
		else if ( restingFrames < RestAfter )
			restingFrames++;
		if ( IsDormant && restingFrames > 0 )
			return true;
		posedAs = plays;
		// The box stays square to the map as its owner turns, as the game's does.
		if ( Hull.IsValid() && Hull.WorldRotation != Rotation.Identity )
			Hull.WorldRotation = Rotation.Identity;
		using var profile = ScopePose.Start();
		var body = bodyAnimator?.Channels;
		var head = headAnimator?.Channels;
		if ( body is null )
		{
			body = shownBody;
			body[ActorAnimator.All] = WholeChannel;
			body[ActorAnimator.Torso] = TorsoChannel;
			body[ActorAnimator.Legs] = LegsChannel;
			head = shownHead;
			(head ?? body)[ActorAnimator.Eyelids] = LidsChannel;
			if ( head is not null )
				head[ActorAnimator.All] = HeadChannel;
		}
		bodyModel.Pose( Renderer, body, time, bodyParameters );
		if ( head is not null )
			headModel.Pose( HeadRenderer, head, time, headParameters );
		return true;
	}

	/// <summary>
	/// One of its joints in the scene, as it's drawn; as its mesh has it while it isn't. All of them are where the model is
	/// once that's a <c>model_death</c>, from where a lost soul's last smoke comes (dhewm3).
	/// </summary>
	internal bool TryGetJoint( string name, out Transform joint )
	{
		if ( IsStill && Key( "model_death" ) is { Length: > 0 } )
		{
			joint = WorldTransform.ToWorld( new Transform( Doom3EntityEvents.Vector( Key( "offsetModel" ) ) ) );
			return true;
		}
		if ( Renderer.IsValid() && Renderer.TryGetBoneTransform( name, out joint ) )
			return true;
		joint = WorldTransform;
		if ( !SetUp() || bodyModel.JointOf( name ) is not { } posed )
			return false;
		joint = WorldTransform.ToWorld( posed );
		return true;
	}

	/// <summary>
	/// A joint in the frame that's being run, on the host. What's drawn is a frame or two behind, in which a fist or a barrel
	/// goes far: a hell knight's hand 6 units a tic as it lets go.
	/// </summary>
	bool TryGetJointNow( string name, out Transform joint )
	{
		if ( IsDead || bodyModel.PoseJoint( bodyAnimator.Channels, script.Now, name ) is not { } now )
			return TryGetJoint( name, out joint );
		joint = WorldTransform.ToWorld( TurnedByLook( name, now ) );
		return true;
	}

	// ---- Its head, a model of its own on a joint of the body (0x10013740)

	/// <summary>
	/// A joint of the head's that isn't where its own animation has it: its parent (null for none), which that is among these
	/// (-1 for one that's where the animation has it), and the body's joint it copies, if any: where that is on its own
	/// parent, or in the world.
	/// </summary>
	sealed record HeadJoint( string Name, string Parent, int ParentAt, string CopiedFrom, bool CopiesWorld );

	readonly List<HeadJoint> headJoints = [];
	Transform[] headPose;
	string headJoint;
	Rotation headJointRest;

	/// <summary>
	/// The joints that copy the body's (<c>copy_joint &lt;body's&gt;</c> names the head's, 0x1000e990), and those between two of
	/// them: a zombie's neck and head turn with its body's. What's on them (jaw, lips, lids) isn't among them, as the engine
	/// has that follow with the head's own animation. <c>copy_joint_world</c> puts one where the body's is instead: the eyes
	/// of a head on whose skeleton they aren't on the head's joint.
	/// </summary>
	void SetUpHead()
	{
		headJoint = Key( "head_joint" ) is { Length: > 0 } named ? named : DefaultHeadJoint;
		headJointRest = bodyModel.JointOf( headJoint )?.Rotation ?? Rotation.Identity;
		var copies = new Dictionary<string, (string From, bool IsWorld)>( StringComparer.OrdinalIgnoreCase );
		const string prefix = "copy_joint ", worldPrefix = "copy_joint_world ";
		foreach ( var key in Doom3EntityEvents.KeysOf( Entity ) )
		{
			bool isWorld = key.StartsWith( worldPrefix, StringComparison.OrdinalIgnoreCase );
			if ( !isWorld && !key.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) )
				continue;
			var from = key[(isWorld ? worldPrefix : prefix).Length..].Trim();
			if ( bodyModel.JointOf( from ) is not null )
				copies[Key( key ) is { Length: > 0 } to ? to : from] = (from, isWorld);
		}
		var joints = headModel.Mesh.Joints;
		var hasCopies = new bool[joints.Count];
		for ( int i = joints.Count - 1; i >= 0; i-- )
			if ( (hasCopies[i] |= copies.ContainsKey( joints[i].Name )) && joints[i].Parent >= 0 )
				hasCopies[joints[i].Parent] = true;
		var places = new int[joints.Count];
		for ( int i = 0; i < joints.Count; i++ )
		{
			var joint = joints[i];
			int parent = joint.Parent < 0 ? -1 : places[joint.Parent];
			var (from, isWorld) = copies.GetValueOrDefault( joint.Name );
			places[i] = -1;
			if ( from is null && (parent < 0 || !hasCopies[i]) )
				continue;
			places[i] = headJoints.Count;
			headJoints.Add( new HeadJoint( joint.Name, joint.Parent < 0 ? null : joints[joint.Parent].Name, parent, from, isWorld ) );
		}
		headPose = new Transform[headJoints.Count];
	}

	/// <summary>Puts the head on the body, on every machine once the body's joints are where they're drawn this frame.</summary>
	internal void PlaceHead()
	{
		if ( headModel is null || IsAtRest || Entity is not { IsHidden: false } || !HeadRenderer.IsValid() || !Renderer.TryGetBoneTransform( headJoint, out var joint ) )
			return;
		var was = HeadRenderer.WorldTransform;
		var now = new Transform( joint.Position, joint.Rotation * headJointRest.Inverse );
		// Where its animation has them is told in the world, from where the model was.
		for ( int i = 0; i < headJoints.Count; i++ )
		{
			var at = headJoints[i];
			if ( at.CopiesWorld )
			{
				if ( Renderer.TryGetBoneTransform( at.CopiedFrom, out var place ) )
					headPose[i] = now.ToLocal( place );
				continue;
			}
			var parent = global::Transform.Zero;
			if ( at.Parent is not null && HeadRenderer.TryGetBoneTransformAnimation( at.Parent, out var animatedParent ) )
				parent = was.ToLocal( animatedParent );
			var local = global::Transform.Zero;
			if ( at.CopiedFrom is { } from )
				Renderer.TryGetBoneTransformLocal( from, out local );
			else if ( HeadRenderer.TryGetBoneTransformAnimation( at.Name, out var animated ) )
				local = parent.ToLocal( was.ToLocal( animated ) );
			headPose[i] = (at.ParentAt < 0 ? parent : headPose[at.ParentAt]).ToWorld( local );
		}
		HeadRenderer.WorldTransform = now;
		for ( int i = 0; i < headJoints.Count; i++ )
			if ( HeadRenderer.Model.Bones.GetBone( headJoints[i].Name ) is { } bone )
				HeadRenderer.SetBoneTransform( bone, headPose[i] );
	}

	/// <summary>Whether it has a head to be placed each frame.</summary>
	internal bool HasHead => HeadRenderer.IsValid();

	/// <summary>On every machine as it dies: what it carried that goes with its life (<c>remove</c>, 0x10010250).</summary>
	void RemoveAttachments()
	{
		if ( !IsDead )
			return;
		foreach ( var follower in Components.GetAll<Doom3JointFollower>( FindMode.EverythingInDescendants ).ToArray() )
			if ( follower.GoesAtDeath )
				follower.GameObject.Destroy();
	}

	// ---- Being there

	/// <summary>Whether its script took it out of others' way.</summary>
	[Sync( SyncFlags.FromHost ), Change( nameof( ApplySolid ) )] bool IsNonSolid { get; set; }

	void ApplySolid()
	{
		bool there = !IsNonSolid && Entity is { IsHidden: false };
		if ( Hull.IsValid() )
			Hull.Enabled = there && !IsBig;
		if ( Components.Get<ModelHitboxes>( FindMode.EverythingInSelf ) is { } hitboxes )
			hitboxes.Enabled = there;
	}

	/// <summary>It was hidden or shown on this machine, which turned its renderers and its box off or on.</summary>
	internal void HiddenChanged()
	{
		ApplySolid();
		// Of one that burst only what's left of it is seen (see ApplyStill).
		if ( IsStill && Renderer.IsValid() && Components.Get<Doom3Particles>() is not null )
			Renderer.Enabled = false;
		if ( bodyParameters is not null )
			Array.Fill( bodyParameters, float.NaN );
		if ( headParameters is not null )
			Array.Fill( headParameters, float.NaN );
	}

	[Sync( SyncFlags.FromHost ), Change( nameof( ApplyShadow ) )] bool HasNoShadow { get; set; }

	void ApplyShadow()
	{
		var type = HasNoShadow || Whole( "noshadows" ) != 0 ? ModelRenderer.ShadowRenderType.Off : ModelRenderer.ShadowRenderType.On;
		if ( Renderer.IsValid() )
			Renderer.RenderType = type;
		if ( HeadRenderer.IsValid() )
			HeadRenderer.RenderType = type;
	}

	BBox Box => Hull.IsValid() ? BBox.FromPositionAndSize( Hull.Center, Hull.Scale ) : new BBox( new Vector3( -16, -16, 0 ), new Vector3( 16, 16, 64 ) );

	/// <summary>Its box in the world.</summary>
	internal BBox Bounds => Box.Translate( WorldPosition );

	/// <summary>
	/// Whether nobody who can be hurt is where it stands (0x100c0400). The guardian can't, and its seekers appear partly in
	/// its box.
	/// </summary>
	bool HasRoom()
	{
		foreach ( var hit in Scene.Trace.Box( Box, WorldPosition, WorldPosition ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "ragdoll" ).RunAll() )
			if ( hit.GameObject?.GetComponentInParent<IDamageable>() is { Health: > 0 } && hit.GameObject.GetComponentInParent<Doom3Actor>() is not { TakesDamage: false } )
				return false;
		return true;
	}

	// ---- The floor

	bool onGround;
	float fallSpeed;
	string floorType;
	GameObject floor;
	Transform floorAt;
	Vector3 restAt;
}
