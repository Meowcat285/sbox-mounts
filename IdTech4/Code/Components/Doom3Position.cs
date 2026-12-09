using System.Globalization;
using IdTech4.Mirror;

namespace IdTech4;

/// <summary>
/// <c>doom3_pos</c>: where the local view is, so a spot can be named and visited again in the original game. Prints one line
/// with the Doom 3 map, the eye in the map's own coordinates (Doom units and axes, as the game's console gives them) with a
/// <c>setviewpos</c> that pastes into dhewm3's console, and the same place in the scene's coordinates; and copies it to the
/// clipboard. Runs on whichever machine types it (host or client), from the local camera. <c>setviewpos</c> takes no pitch,
/// so the pitch is only in the angles before it.
/// </summary>
public static class Doom3Position
{
	[ConCmd( "doom3_pos", Help = "Print the Doom 3 map and the eye's position and angles in Doom units (with a setviewpos for dhewm3's console) and s&box units, and copy the line to the clipboard" )]
	static void PrintPosition()
	{
		var line = Describe( Game.ActiveScene );
		Log.Info( line );
		try
		{
			Sandbox.UI.Clipboard.SetText( line );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"doom3_pos: couldn't copy to the clipboard: {ex.Message}" );
		}
	}

	/// <summary>The line <c>doom3_pos</c> prints for a scene's main camera.</summary>
	public static string Describe( Scene scene )
	{
		if ( scene?.Camera is not { } camera )
			return "doom3_pos: no scene with a camera";
		var eye = camera.WorldPosition;
		var view = camera.WorldRotation;
		var sbox = $"sbox eye {V( eye )} angles {A( view.Angles() )}";

		var world = scene.GetAllComponents<Doom3Entity>().FirstOrDefault( x => x.IsWorld );
		if ( world is null || string.IsNullOrEmpty( world.MapName ) )
			return $"doom3_pos: not a Doom 3 map | {sbox}";

		var (origin, rotation) = Doom3Mirror.WorldToMap( world, eye, view );
		var angles = rotation.Angles();
		// dhewm3's console (as a black box, 2026-12-09): "usage: setviewpos <x> <y> <z> <yaw>", no pitch (five arguments
		// give the usage); z is the eye, not the feet: after setviewpos -3632 -3416 260 45 on Mars City 1 getviewpos gave
		// z 260.36, and at the start (feet at z 192) 260.25; after a setviewpos to pair 0022's eye, getviewpos and getcamera
		// both gave that eye exactly.
		// The eye as it is: from the s&box player's own camera that's 64 above its feet, where Doom's standing eye is about 68,
		// so dhewm3's player then stands about 4 units lower than the mount's.
		var setViewPos = $"setviewpos {N( origin.x )} {N( origin.y )} {N( origin.z )} {N( angles.yaw )}";
		return $"doom3_pos: map {world.MapName} ({world.Mount}) | doom eye {V( origin )} angles {A( angles )} | {setViewPos} | {sbox}";
	}

	static string V( Vector3 v ) => string.Create( CultureInfo.InvariantCulture, $"({N( v.x )} {N( v.y )} {N( v.z )})" );

	static string A( Angles a ) => string.Create( CultureInfo.InvariantCulture, $"(pitch {N( a.pitch )} yaw {N( a.yaw )} roll {N( a.roll )})" );

	/// <summary>Two decimals at most, and no "-0".</summary>
	static string N( float f )
	{
		var text = f.ToString( "0.##", CultureInfo.InvariantCulture );
		return text == "-0" ? "0" : text;
	}
}
