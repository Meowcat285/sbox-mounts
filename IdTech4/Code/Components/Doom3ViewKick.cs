namespace IdTech4;

/// <summary>
/// The view kick that Doom 3's idPlayerView gives the local player's camera (an fx <c>shake</c> action calls its
/// DamageImpulse). Each machine kicks its own player's camera; times are game milliseconds.
/// </summary>
/// <remarks>
/// From base gamex86.dll:
/// <list type="bullet">
/// <item>DamageImpulse (0x10087b10), from a damage dict with <c>kick_time</c> and <c>kick_amplitude</c> (an fx shake makes
/// one from its time and amplitude, 0x10030cc5..0x10030d10) and a direction in the player's space (the shake's
/// <c>offset</c>): the kick ends at time + g_kickTime × kick_time ms; its angles are pitch = dir.x + dir.z, yaw = dir.y ×
/// 0.5, roll = dir.y, times kick_amplitude unless that's 0 (0x10087c45..0x10087cdc).</item>
/// <item>AngleOffset (0x10088070): while it lasts, the view turns by those angles × (end − time)² × g_kickAmplitude,
/// each clamped to ±70°.</item>
/// </list>
/// g_kickTime 1 and g_kickAmplitude 0.0001 are the values dhewm3's view_kick shows (fx/teleporter, kick_time 125,
/// amplitude 2.5, offset (−1, 0, 0): pitch −3.9062 at its first tic, −2.916 a tic later). The game skips a whole
/// DamageImpulse while its last one is under 150 ms old: idPlayerView's lastDamageTime (+0x1B8, seconds), when above 0,
/// as int(lastDamageTime × 1000) + 150 > the game time (0x10087b17..0x10087b53); lastDamageTime is set to now at the end of
/// every DamageImpulse that isn't skipped (0x10087ee1) and put far in the past by ClearEffects (0x100879e0). The game's
/// player damage calls DamageImpulse too; the mount has no damage kick yet, so only fx shakes count here.
/// </remarks>
[Title( "Doom 3 View Kick" ), Category( "Doom 3" ), Icon( "vibration" )]
public sealed class Doom3ViewKick : Component, ICameraModifier
{
	const float KickTime = 1, KickAmplitude = 0.0001f, Clamp = 70;

	int finishMs;
	Angles kick;
	/// <summary>The game time of the last DamageImpulse that wasn't skipped (lastDamageTime); none yet when below 0.</summary>
	int lastImpulseMs = -1;

	int ICameraModifier.CameraOrder => 50;

	/// <summary>The scene's kick, made the first time it's needed (on an object that's neither saved nor networked).</summary>
	static Doom3ViewKick For( Scene scene )
	{
		if ( scene is null )
			return null;
		var found = scene.GetAllComponents<Doom3ViewKick>().FirstOrDefault();
		if ( found.IsValid() )
			return found;
		using ( scene.Push() )
		{
			var go = new GameObject( true, "Doom 3 view kick" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			return go.AddComponent<Doom3ViewKick>();
		}
	}

	/// <summary>DamageImpulse's kick, for this machine's player.</summary>
	public static void Impulse( Scene scene, Vector3 localDirection, float kickTime, float kickAmplitude )
	{
		if ( kickTime == 0 || For( scene ) is not { } view || Doom3ScriptSystem.Get( scene ) is not { } scripts )
			return;
		int now = scripts.GameTime;
		// A clock that went back (a new map's) has no last one, as the game's ClearEffects puts it in the past
		if ( view.lastImpulseMs > 0 && view.lastImpulseMs <= now && view.lastImpulseMs + 150 > now )
			return;
		view.lastImpulseMs = now;
		view.finishMs = now + (int)(KickTime * kickTime);
		var angles = new Angles( localDirection.x + localDirection.z, localDirection.y * 0.5f, localDirection.y );
		if ( kickAmplitude != 0 )
			angles *= kickAmplitude;
		view.kick = angles;
	}

	/// <summary>The kick's angles at a game time (AngleOffset).</summary>
	public Angles OffsetAt( float timeMs )
	{
		// One from well ahead of now is from before the clock went back (a save was loaded): over too, where the curve would give
		// it a huge angle. A little ahead can be the drawing time just before the frame it came in.
		if ( timeMs >= finishMs || timeMs < lastImpulseMs - 150 )
			return Angles.Zero;
		float d = finishMs - timeMs;
		float scale = d * d * KickAmplitude;
		return new Angles( Math.Clamp( kick.pitch * scale, -Clamp, Clamp ), Math.Clamp( kick.yaw * scale, -Clamp, Clamp ), Math.Clamp( kick.roll * scale, -Clamp, Clamp ) );
	}

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( camera != Scene.Camera || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		var offset = OffsetAt( scripts.GameTimeAt( Time.NowDouble ) );
		if ( offset == Angles.Zero )
		{
			// Over, with nothing of Doom 3's left to kick again: it goes, rather than be asked for every frame from now on.
			if ( !scripts.HasContent )
				GameObject.Destroy();
			return;
		}
		view.Rotation *= Rotation.From( offset );
	}
}
