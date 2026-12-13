using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// The model of a Doom 3 weapon held in third person, posed as the game poses it: the animation its script last played
/// (see <c>Doom3Weapon.WorldAnim.cs</c>), on this machine's clock, blended in from the pose it had, and the barrels' spin
/// (<c>setJointAngle</c> on the world model) on top. The animation's time is set here every frame, so the engine doesn't
/// advance it on its own.
/// </summary>
[Title( "Doom 3 Weapon World Pose" ), Category( "Doom 3" ), Icon( "accessibility" ), Hide]
public sealed class Doom3WeaponWorldPose : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>The sequence playing, when it started (scene seconds), how long it is, whether it loops.</summary>
	string sequence;
	double start;
	float duration;
	bool cycle;

	/// <summary>Where the animation's time was last set, so a sequence played again is seen to start over.</summary>
	string appliedSequence;

	/// <summary>A bone that spins about one of its own axes, and how far it's turned (degrees).</summary>
	internal (string Bone, Vector3 Axis, float Degrees) Spin { get; set; }

	/// <summary>The pose the animation blends in from, in the model's space, and when and for how long.</summary>
	Transform[] blendFrom;
	double blendStart;
	float blendTime;

	/// <summary>Every bone as it was last drawn, in the model's space; null when nothing was overridden.</summary>
	Transform[] lastPose;
	Transform[] poseBuffer, blendBuffer, blendFromBuffer;
	bool[] doneBuffer;

	static readonly ProfileScope ScopeUpdate = new( "Doom3WeaponWorldPose.Update" );
	static readonly ProfileScope ScopePose = new( "Doom3WeaponWorldPose.Pose" );

	/// <summary>The sequence asked for has ended (not a cycle).</summary>
	internal bool IsDone => sequence is not null && !cycle && Time.NowDouble - start >= duration;

	/// <summary>Drawn in the mesh's bind pose: nothing has been played on it yet.</summary>
	bool bindPose;

	/// <summary>
	/// The mesh's bind pose until something is played: the game sets the world model's mesh and plays nothing on it
	/// (0x100a0b90), so it's drawn so until the script plays an animation it has (the chaingun's, during its raise, which its
	/// world model has no animation for).
	/// </summary>
	internal void ShowBindPose()
	{
		if ( !Renderer.IsValid() )
			return;
		sequence = null;
		appliedSequence = null;
		blendFrom = null;
		bindPose = true;
		Renderer.Sequence.Name = "";
	}

	/// <summary>
	/// Play a sequence from now, over so long (seconds), looping or not, blended in over <paramref name="blend"/> seconds from
	/// the pose drawn last.
	/// </summary>
	internal void Play( string name, float length, bool loops, float blend )
	{
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( name ) )
			return;
		// What was drawn last is what's blended from: the pose before this frame's animation.
		blendFrom = blend > 0 && (sequence is not null || bindPose) && CurrentPose() is { } pose ? pose : null;
		blendStart = Time.NowDouble;
		blendTime = blend;
		bindPose = false;
		sequence = name;
		start = Time.NowDouble;
		duration = Math.Max( length, 0 );
		cycle = loops;
		Apply();
	}

	/// <summary>The pose now, in the model's space, copied into the blend-from buffer.</summary>
	Transform[] CurrentPose()
	{
		if ( Renderer.Model is not { } model || !Renderer.SceneModel.IsValid() )
			return null;
		if ( lastPose is not null && lastPose.Length == model.BoneCount )
		{
			var copy = Sized( ref blendFromBuffer, lastPose.Length );
			Array.Copy( lastPose, copy, copy.Length );
			return copy;
		}
		var basis = Renderer.SceneModel.Transform;
		var from = Sized( ref blendFromBuffer, model.BoneCount );
		foreach ( var bone in model.Bones.AllBones )
			from[bone.Index] = Renderer.TryGetBoneTransformAnimation( bone, out var world ) ? basis.ToLocal( world ) : global::Transform.Zero;
		return from;
	}

	void Apply()
	{
		if ( !Renderer.IsValid() || sequence is null )
			return;
		if ( appliedSequence != sequence )
		{
			Renderer.Sequence.Name = sequence;
			Renderer.Sequence.Looping = false;
			appliedSequence = sequence;
		}
		float elapsed = (float)Math.Max( Time.NowDouble - start, 0 );
		Renderer.Sequence.Time = cycle && duration > 0 ? elapsed % duration : Math.Min( elapsed, duration );
	}

	protected override void OnUpdate()
	{
		using var _ = ScopeUpdate.Start();
		Apply();
	}

	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || Renderer.Model is not { } model || !Renderer.SceneModel.IsValid() )
			return;
		float blend = blendFrom is not null && blendTime > 0 ? (float)((Time.NowDouble - blendStart) / blendTime) : 1;
		if ( blend >= 1 )
			blendFrom = null;
		var (boneName, axis, degrees) = Spin;
		var spun = string.IsNullOrEmpty( boneName ) || degrees % 360 == 0 ? null : model.Bones.GetBone( boneName );
		if ( blendFrom is null && spun is null && !bindPose )
		{
			// Nothing of its own on top: the animation as the engine poses it.
			if ( lastPose is not null )
			{
				Renderer.ClearPhysicsBones();
				lastPose = null;
			}
			return;
		}

		using var _ = ScopePose.Start();
		Renderer.ClearPhysicsBones();
		// In the model's space, as the engine's own ModelPhysics takes the animation's pose.
		var basis = Renderer.SceneModel.Transform;
		var pose = Sized( ref poseBuffer, model.BoneCount );
		foreach ( var bone in model.Bones.AllBones )
		{
			if ( bindPose )
				pose[bone.Index] = bone.LocalTransform;
			else if ( !Renderer.TryGetBoneTransformAnimation( bone, out var world ) )
				return;
			else
				pose[bone.Index] = basis.ToLocal( world );
		}

		if ( blendFrom is not null && blendFrom.Length == pose.Length )
		{
			var blended = Sized( ref blendBuffer, pose.Length );
			var done = Sized( ref doneBuffer, pose.Length );
			Array.Clear( done );
			foreach ( var bone in model.Bones.AllBones )
				Blend( bone, pose, blendFrom, blended, done, blend );
			pose = blended;
		}

		// The spinning bone and all under it, turned about its own axis (JOINTMOD_LOCAL).
		if ( spun is not null )
		{
			var pivot = pose[spun.Index];
			var turn = Rotation.FromAxis( pivot.Rotation * axis, degrees );
			foreach ( var child in model.Bones.AllBones )
			{
				if ( !IsUnder( child, spun ) )
					continue;
				var p = pose[child.Index];
				pose[child.Index] = new Transform( pivot.Position + turn * (p.Position - pivot.Position), turn * p.Rotation, p.Scale );
			}
		}

		foreach ( var bone in model.Bones.AllBones )
			Renderer.SetBoneTransform( bone, pose[bone.Index] );
		// Kept for the next blend: the pose drawn, spin and all (the game blends what's drawn too).
		lastPose = pose;
	}

	static T[] Sized<T>( ref T[] buffer, int length )
	{
		if ( buffer is null || buffer.Length != length )
			buffer = new T[length];
		return buffer;
	}

	/// <summary>A bone partway from one pose to another, by where it is from its parent, once its parent is done.</summary>
	static void Blend( BoneCollection.Bone bone, Transform[] to, Transform[] from, Transform[] blended, bool[] done, float t )
	{
		if ( done[bone.Index] )
			return;
		done[bone.Index] = true;
		var parent = bone.Parent;
		var localFrom = parent is null ? from[bone.Index] : from[parent.Index].ToLocal( from[bone.Index] );
		var localTo = parent is null ? to[bone.Index] : to[parent.Index].ToLocal( to[bone.Index] );
		var local = new Transform( localFrom.Position.LerpTo( localTo.Position, t ), Rotation.Slerp( localFrom.Rotation, localTo.Rotation, t ), localTo.Scale );
		if ( parent is null )
		{
			blended[bone.Index] = local;
			return;
		}
		Blend( parent, to, from, blended, done, t );
		blended[bone.Index] = blended[parent.Index].ToWorld( local );
	}

	static bool IsUnder( BoneCollection.Bone bone, BoneCollection.Bone ancestor )
	{
		for ( int depth = 0; bone is not null && depth < 256; depth++, bone = bone.Parent )
		{
			if ( bone == ancestor )
				return true;
		}
		return false;
	}
}
