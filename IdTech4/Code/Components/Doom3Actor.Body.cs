using IdTech4.Actors;

namespace IdTech4;

// An actor's body: its pose and its head's, what it collides with, and the floor under it.
public sealed partial class Doom3Actor
{
	/// <summary>The game's gravity, in units a second a second, and how long its frames are taken to be.</summary>
	const float Gravity = 1066, FrameSeconds = 0.016f;

	/// <summary>How far above a floor things come to rest, which is where they're spawned too (0x100bdc0e).</summary>
	internal const float FloorGap = 0.25f;

	/// <summary>What it falls past: it's stopped by the world and its things, not by who else is about.</summary>
	static readonly string[] fallsPast = ["trigger", "npc", "player", "ragdoll", "playerclip"];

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
		bodyModel = ActorModel.Find( game, Key( "model" ), false, Doom3EntityEvents.Vector( Key( "offsetModel" ) ) );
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
		}
		hasGravity = Whole( "animate_z" ) == 0;
		return true;
	}

	static float[] Use( ActorModel model, SkinnedModelRenderer renderer )
	{
		renderer.Animation.Graph = model.Graph;
		renderer.UseAnimGraph = true;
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

	/// <summary>Its pose by the game's clock, on every machine, until it's dead: then its ragdoll has it, or it stays as it is.</summary>
	bool IDoom3Animated.Animate( int time )
	{
		if ( !this.IsValid() || !Active || IsDead || failed )
			return false;
		if ( !SetUp() || !IsShown )
			return true;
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

	/// <summary>One of its joints in the scene, as it's drawn; as its mesh has it while it isn't.</summary>
	internal bool TryGetJoint( string name, out Transform joint )
	{
		if ( Renderer.IsValid() && Renderer.TryGetBoneTransform( name, out joint ) )
			return true;
		joint = WorldTransform;
		if ( !SetUp() || bodyModel.JointOf( name ) is not { } posed )
			return false;
		joint = WorldTransform.ToWorld( posed );
		return true;
	}

	// ---- Its head, a model of its own on a joint of the body (0x10013740)

	/// <summary>
	/// A joint of the head's that isn't where its own animation has it: which its parent is among these (-1 for one that's
	/// where the mesh has it), where it is in that, and the body's joint it copies, if any.
	/// </summary>
	sealed record HeadJoint( string Name, int Parent, Transform ParentPose, Transform Local, string CopiedFrom );

	readonly List<HeadJoint> headJoints = [];
	Transform[] headPose;
	string headJoint;
	Rotation headJointRest;

	/// <summary>
	/// The joints that copy the body's (<c>copy_joint &lt;body's&gt;</c> names the head's, 0x1000e990), with all that's on them:
	/// a zombie's neck and head turn with its body's.
	/// </summary>
	void SetUpHead()
	{
		headJoint = Key( "head_joint" ) is { Length: > 0 } named ? named : DefaultHeadJoint;
		headJointRest = bodyModel.JointOf( headJoint )?.Rotation ?? Rotation.Identity;
		var copies = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		const string prefix = "copy_joint ";
		foreach ( var key in Doom3EntityEvents.KeysOf( Entity ).Where( x => x.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) )
		{
			var from = key[prefix.Length..].Trim();
			copies[Key( key ) is { Length: > 0 } to ? to : from] = from;
		}
		var joints = headModel.Mesh.Joints;
		var places = new int[joints.Count];
		for ( int i = 0; i < joints.Count; i++ )
		{
			var joint = joints[i];
			int parent = joint.Parent < 0 ? -1 : places[joint.Parent];
			var from = copies.GetValueOrDefault( joint.Name );
			places[i] = -1;
			if ( parent < 0 && from is null )
				continue;
			places[i] = headJoints.Count;
			var parentPose = joint.Parent < 0 ? global::Transform.Zero : joints[joint.Parent].Pose;
			headJoints.Add( new HeadJoint( joint.Name, parent, parentPose, joint.Parent < 0 ? joint.Pose : parentPose.ToLocal( joint.Pose ), from ) );
		}
		headPose = new Transform[headJoints.Count];
	}

	/// <summary>Puts the head on the body, on every machine once the body's joints are where they're drawn this frame.</summary>
	internal void PlaceHead()
	{
		if ( headModel is null || !IsShown || !HeadRenderer.IsValid() || !Renderer.TryGetBoneTransform( headJoint, out var joint ) )
			return;
		HeadRenderer.WorldTransform = new Transform( joint.Position, joint.Rotation * headJointRest.Inverse );
		for ( int i = 0; i < headJoints.Count; i++ )
		{
			var at = headJoints[i];
			var local = at.CopiedFrom is { } from && Renderer.TryGetBoneTransformLocal( from, out var copied ) ? copied : at.Local;
			headPose[i] = (at.Parent < 0 ? at.ParentPose : headPose[at.Parent]).ToWorld( local );
			if ( HeadRenderer.Model.Bones.GetBone( at.Name ) is { } bone )
				HeadRenderer.SetBoneTransform( bone, headPose[i] );
		}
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
			Hull.Enabled = there;
		if ( Components.Get<ModelHitboxes>( FindMode.EverythingInSelf ) is { } hitboxes )
			hitboxes.Enabled = there;
	}

	/// <summary>It was hidden or shown on this machine, which turned its renderers and its box off or on.</summary>
	internal void HiddenChanged()
	{
		ApplySolid();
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

	/// <summary>Whether nobody who can be hurt is where it stands (0x100c0400).</summary>
	bool HasRoom()
	{
		foreach ( var hit in Scene.Trace.Box( Box, WorldPosition, WorldPosition ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "ragdoll" ).RunAll() )
			if ( hit.GameObject?.GetComponentInParent<IDamageable>() is not null )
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

	/// <summary>
	/// A frame of falling, or of riding on what it stands on. Nothing is traced while it's at rest on a floor that hasn't
	/// moved.
	/// </summary>
	void Fall( int now )
	{
		if ( !hasGravity || !clips || moveType is MoveType.Fly or MoveType.Static || Entity.IsBound )
		{
			fallSpeed = 0;
			return;
		}
		var from = WorldPosition;
		if ( onGround && from == restAt && floor.IsValid() )
		{
			var floorNow = floor.WorldTransform;
			if ( floorNow == floorAt )
				return;
			from += floorNow.Position - floorAt.Position;
		}
		fallSpeed += Gravity * FrameSeconds;
		// Up a little first, so that a lift that has come up into it doesn't count as something it's stuck in.
		var top = from + Vector3.Up * (onGround ? 1 : 0);
		var to = from + Vector3.Down * (onGround ? 2 : fallSpeed * FrameSeconds + FloorGap);
		var tr = Scene.Trace.Box( Box, top, to ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( fallsPast ).Run();
		bool lands = tr.Hit || tr.StartedSolid;
		var at = tr.StartedSolid ? from : tr.Hit ? tr.EndPosition + Vector3.Up * FloorGap : to + Vector3.Up * FloorGap;
		// Not lifted off a floor it was put closer to than it would come to rest.
		if ( tr.Hit && !onGround && at.z > from.z )
			at = from;
		if ( lands )
		{
			fallSpeed = 0;
			floor = tr.GameObject;
			floorAt = floor.IsValid() ? floor.WorldTransform : default;
			floorType = Doom3Surfaces.TypeOf( tr );
			restAt = at;
		}
		if ( lands != onGround )
			SetFlag( "AI_ONGROUND", onGround = lands );
		if ( at == WorldPosition )
			return;
		moved = true;
		WorldPosition = at;
	}
}
