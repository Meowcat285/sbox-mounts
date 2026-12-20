namespace IdTech4;

/// <summary>
/// The model of a Doom 3 weapon in first person: posed by its weapon's script rather than by its own clock, placed at
/// the eye and drawn as if seen with the game's field of view.
/// </summary>
[Title( "Doom 3 Weapon View" ), Category( "Doom 3" ), Icon( "back_hand" )]
public sealed class Doom3WeaponView : Component
{
	/// <summary>
	/// How tall the game's view is, in degrees: 90 across (<c>g_fov</c>'s default) at 4:3. The game keeps it so at 16:9
	/// and 16:10 (<c>r_aspectRatio</c>), widening the view instead, and draws the weapon with the same view (gamex86.dll).
	/// It's kept so at any shape here.
	/// </summary>
	const float GameFieldOfView = 73.74f;

	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public Doom3Weapon Weapon { get; set; }

	/// <summary>Where the model is from the eye: the <c>offset</c> of its model declaration.</summary>
	[Property] public Vector3 Offset { get; set; }

	/// <summary>A bone that spins about its own axis, and how far it's turned, such as the chaingun's barrels.</summary>
	internal (string Bone, Vector3 Axis, float Degrees) Spin { get; set; }

	string sequence;
	int serial;

	/// <summary>The play (<see cref="Doom3Weapon.AnimationPose"/>'s serial) that the bones were last posed with.</summary>
	internal int PosedSerial { get; private set; }

	/// <summary>The pose that the animation blends in from, in the model's space, and when and for how long.</summary>
	Transform[] blendFrom;
	float blendStart, blendTime;

	/// <summary>Where the model was, unscaled, when this frame's bones were posed.</summary>
	Transform animatedAt;

	/// <summary>Every bone as it was last drawn, in the model's space, before the barrels' spin (one of the buffers below).</summary>
	Transform[] lastPose;

	// Kept from frame to frame, so that posing the bones allocates nothing (made new, they'd be a few arrays of the bone
	// count every frame, package P2 close-out): the pose, the blended pose, the spun copy, and the pose a blend comes from.
	Transform[] poseBuffer, blendBuffer, spinBuffer, blendFromBuffer;
	bool[] doneBuffer;

	protected override void OnUpdate()
	{
		if ( !Renderer.IsValid() || !Weapon.IsValid() )
			return;

		// Where the bones are posed this frame: nothing moves the model between now and then, and the camera moves it
		// afterwards.
		animatedAt = Renderer.WorldTransform.WithScale( 1 );

		var (name, time, playSerial, playBlend) = Weapon.AnimationPose;
		if ( string.IsNullOrEmpty( name ) )
			return;
		if ( serial != playSerial )
		{
			// Blend in from the pose as it was last drawn, as the game blends from what was playing.
			blendFrom = playBlend > 0 && sequence is not null && lastPose is not null ? CopyInto( ref blendFromBuffer, lastPose ) : null;
			blendStart = Time.Now;
			blendTime = playBlend;
			serial = playSerial;

			// The bones are posed before the frame is drawn, with what's overridden then: held where they were, the new
			// animation isn't seen for a frame without the blend.
			if ( blendFrom is not null && Renderer.Model is { } model && blendFrom.Length == model.BoneCount )
			{
				Renderer.ClearPhysicsBones();
				Override( model, blendFrom, true );
			}
		}
		if ( sequence != name )
		{
			Renderer.Sequence.Name = name;
			Renderer.Sequence.Looping = false;
			sequence = name;
		}
		// Not before the renderer has its scene model (the first frame after a save's load), when setting the time throws;
		// the name is kept and put on it then.
		if ( Renderer.SceneModel.IsValid() )
			Renderer.Sequence.Time = time;
	}

	static T[] Sized<T>( ref T[] buffer, int length )
	{
		if ( buffer is null || buffer.Length != length )
			buffer = new T[length];
		return buffer;
	}

	static Transform[] CopyInto( ref Transform[] buffer, Transform[] from )
	{
		var to = Sized( ref buffer, from.Length );
		Array.Copy( from, to, from.Length );
		return to;
	}

	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || Renderer.Model is not { } model )
			return;
		Renderer.ClearPhysicsBones();

		float blend = blendFrom is not null && blendTime > 0 ? (Time.Now - blendStart) / blendTime : 1;
		if ( blend >= 1 )
			blendFrom = null;

		// What the animation has, in the model's space. The engine gives it in the world as the model was placed when the
		// bones were posed, before the camera moved it, and without the model's squash, which is put on what's overridden
		// as on the rest. Taken from where the model is now, the bones would trail behind as the view turns.
		var basis = animatedAt == default ? Renderer.WorldTransform.WithScale( 1 ) : animatedAt;
		var pose = Sized( ref poseBuffer, model.BoneCount );
		foreach ( var bone in model.Bones.AllBones )
		{
			if ( !Renderer.TryGetBoneTransformAnimation( bone, out var world ) )
			{
				lastPose = null;
				return;
			}
			pose[bone.Index] = basis.ToLocal( world );
		}

		// Blended with where it was, each bone from its parent, so that none stretches.
		if ( blendFrom is not null && blendFrom.Length == pose.Length )
		{
			var blended = Sized( ref blendBuffer, pose.Length );
			var done = Sized( ref doneBuffer, pose.Length );
			Array.Clear( done );
			foreach ( var bone in model.Bones.AllBones )
				Blend( bone, pose, blendFrom, blended, done, blend );
			pose = blended;
		}
		lastPose = pose;
		PosedSerial = serial;
		Override( model, pose, blendFrom is not null );
		// The screens and their light on the joints as posed now, the camera having placed the model already.
		Weapon.PlaceScreens( Renderer, pose );
	}

	/// <summary>
	/// Pose the bones so, in the model's space, with the barrels' spin on top: all of them, or only those that spin.
	/// </summary>
	void Override( Model model, Transform[] pose, bool all )
	{
		var (boneName, axis, degrees) = Spin;
		var spun = string.IsNullOrEmpty( boneName ) || degrees == 0 ? null : model.Bones.GetBone( boneName );
		if ( !all && spun is null )
			return;

		// The spinning bone and all under it, turned about it.
		if ( spun is not null )
		{
			pose = CopyInto( ref spinBuffer, pose );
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
		{
			if ( all || spun is not null && IsUnder( bone, spun ) )
				Renderer.SetBoneTransform( bone, pose[bone.Index] );
		}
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

	/// <summary>
	/// At the eye, facing where it faces. It's squashed toward the middle of the view as much as the camera sees wider
	/// than the game did, so that it fills as much of the screen as it did.
	/// </summary>
	internal void Place( CameraComponent camera, in CameraView view )
	{
		float vertical = view.FieldOfView;
		if ( camera.FovAxis == CameraComponent.Axis.Horizontal )
			vertical = 2 * MathF.Atan( MathF.Tan( view.FieldOfView.DegreeToRadian() / 2 ) / Math.Max( Screen.Aspect, 0.1f ) ).RadianToDegree();
		float scale = MathF.Tan( vertical.DegreeToRadian() / 2 ) / MathF.Tan( GameFieldOfView.DegreeToRadian() / 2 );
		var squash = new Vector3( 1, scale, scale );
		WorldTransform = new Transform( view.Position + view.Rotation * (Offset * squash), view.Rotation, squash );
	}
}
