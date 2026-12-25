namespace IdTech4;

/// <summary>
/// A cutscene's camera (idCameraAnim) without its view: players keep theirs, and what the map does when the camera ends
/// still happens, at the time it would. Most cutscenes start the fight that follows them that way: the guardian's and the
/// cyberdemon's cameras are all that activates them.
/// </summary>
/// <remarks>
/// <para>
/// From base gamex86.dll: activating it starts it, or stops it when it runs (0x1001b8d0). It stops by itself once the
/// frame it's at is past the last but one of its md5camera. Each cut it has come to takes it a frame further, as what's
/// looked through (0x1001b2e0; its Think, 0x1001b220, would only stop it later). dhewm3: 17.917 s for admin's 436 frames
/// with 5 cuts. Stopping it activates its targets with whoever activated it (0x1001b170). No camera in the maps has a
/// <c>cycle</c>.
/// </para>
/// <para>
/// The game lets only the camera that's looked through do that, and players can't start a second one, as they stand still
/// meanwhile. They don't here, so each camera runs to its end by itself. What else a cutscene does as it starts isn't done:
/// everything that isn't <c>cinematic</c> stands still, and monsters that have an enemy, and what they fired, go
/// (0x10038940).
/// </para>
/// </remarks>
[Title( "Doom 3 Camera Animation" ), Category( "Doom 3" ), Icon( "videocam" )]
public sealed class Doom3CameraAnim : Component, IDoom3Activatable, IDoom3Saved
{
	/// <summary>How long it runs, in seconds.</summary>
	[Property] public float Length { get; set; }

	bool isRunning;

	string IDoom3Saved.StateName => "cameraAnim";

	void IDoom3Saved.KeepState( Doom3StateFields state ) => isRunning = state.Value( "running", isRunning );

	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority || Doom3ScriptSystem.Get( Scene ) is not { } scripts )
			return;
		if ( isRunning )
		{
			Stop( activator );
			return;
		}
		isRunning = true;
		scripts.Post( this, Length, Doom3PostedEvents.StopCamera, activator );
	}

	internal void Stop( GameObject activator )
	{
		isRunning = false;
		Doom3ScriptSystem.Get( Scene )?.CancelPosted( this, Doom3PostedEvents.StopCamera );
		Components.Get<Doom3Entity>()?.ActivateTargets( activator );
	}

	/// <summary>The seconds that a camera of so many frames and cuts runs.</summary>
	internal static float LengthOf( int frames, int cuts, float rate ) => rate > 0 ? MathF.Max( 0, frames - cuts - 1 ) / rate : 0;
}

/// <summary>
/// <c>info_player_teleport</c> (idPlayerStart, activate 0x10055380 of base gamex86.dll): puts the player at its place,
/// looking its way (0x10050dc0). The game has one player. Here every player goes, side by side, since the way behind them
/// is often shut for good: hell1's portal and hellhole's cutscene work once.
/// </summary>
[Title( "Doom 3 Player Teleport" ), Category( "Doom 3" ), Icon( "move_down" )]
public sealed class Doom3PlayerTeleport : Component, IDoom3Activatable
{
	public void Activate( GameObject activator )
	{
		if ( Doom3EntitySync.IsAuthority )
			Doom3Entity.MovePlayers( WorldPosition, WorldRotation.Yaw() );
	}
}
