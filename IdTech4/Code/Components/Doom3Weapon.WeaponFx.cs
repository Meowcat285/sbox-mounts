using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Resurrection of Evil's weapon lights, particles and smoke that a weapon script turns on and off by name
/// (<c>startWeaponLight</c>, <c>startWeaponParticle</c>, <c>startWeaponSmoke</c> and their stops; only the grabber uses them),
/// as d3xp's gamex86.dll has them.
/// </summary>
/// <remarks>
/// <para>
/// Made with the weapon (0x100BE584.., 0x100BEB58..): every def key <c>weapon_particle*</c> names a particle with
/// <c>&lt;name&gt;_joint</c> (a view model joint), <c>&lt;name&gt;_smoke</c> (1: let go through the smoke system; 0: a
/// <c>.prt</c> model) and <c>&lt;name&gt;_particle</c>; every <c>weapon_light*</c> a point light with <c>&lt;name&gt;_joint</c>,
/// <c>&lt;name&gt;_shader</c> and <c>&lt;name&gt;_radius</c> (all three box axes; default 0), its parms left at 0 (the
/// light's render struct is zeroed, 0x100BEB73).
/// </para>
/// <para>
/// startWeaponParticle (0x100BC720) marks it on with its start time and shows a model particle (dhewm3: its parm 4 minus
/// that time, parm 5 0, so its cycles start then); stop (0x100BC7F0) marks it off and hides it. startWeaponLight
/// (0x100BC8B0) marks it on with its start time; stop (0x100BC940) off and frees the light.
/// Each frame (0x100B9FCC..0x100BA1FA) an on particle with smoke is let go at its joint until the smoke system is done with
/// it, then it's off; a model particle and an on light are placed at the joint (GetGlobalJointTransform with the view flag).
/// startWeaponSmoke (0x100B5450) sets the muzzle smoke's start time to now, as a shot does, and stop clears it (0x100B5460);
/// the muzzle smoke is let go at <c>smoke_joint</c> when the def has one (0x100BD800, 0x100B9EA6).
/// </para>
/// <para>
/// dhewm3 (doom3-particle-trace light dumps, -game d3xp, grabber pulling a box): the barrel, side and GUI lights at their
/// joints, radii 50/50/50/3, parms (0, 0, 0, 0), no_shadows; <c>grabber_upper</c> drawn. Inferred, not read: the light's struct
/// also gets the owner's entity number + 1 (0x100BEE0A), taken as "seen in the owner's view only". Here they're the owner's
/// alone: the script that turns them on runs on the owner, and nothing of them is sent. In third person the world
/// model's joint of that name is used when it has one; the grabber's world model has only <c>particle_upper</c>.
/// </para>
/// </remarks>
public sealed partial class Doom3Weapon
{
	sealed class FxLight
	{
		public string Joint, Shader;
		public float Radius;
		public bool On;
		public PointLight Light;
		public Doom3LightRecord Record;
		public MaterialStage Stage;
		public readonly float[] Parms = new float[Expression.ParmCount];
	}

	sealed class FxParticle
	{
		public string Joint, Particle;
		public bool Smoke, On;
		public int StartMs, PreviousMs;
		public Doom3Particles Model;
	}

	Dictionary<string, FxLight> fxLights;
	Dictionary<string, FxParticle> fxParticles;
	string fxFor;
	readonly List<Resource> fxImages = [];

	/// <summary>The nozzle glow's colour scale (parm 5, see <see cref="UpdateNozzle"/>) and when it was last worked out; below 0 for none.</summary>
	float nozzleGlow = -1;
	int nozzleGlowAt;
	FxLight nozzleLight;

	const float GrabBeamWidth = 6;
	static readonly (int Parm, float Value)[] GrabBeamParms = [(0, 0.0235f), (1, 0.843f), (2, 0.969f), (3, 0.2f), (6, 1)];
	readonly GameObject[] grabBeamTargets = new GameObject[1];
	Doom3BeamDraw grabBeam;

	static readonly Sandbox.Diagnostics.ProfileScope ScopeWeaponFx = new( "Doom3Weapon.WeaponFx" );

	/// <summary>The weapon's lights and particles from its def, read once per weapon def.</summary>
	void ReadWeaponFx()
	{
		if ( fxFor == Definition && fxLights is not null )
			return;
		ClearWeaponFx();
		fxFor = Definition;
		fxLights = new( StringComparer.OrdinalIgnoreCase );
		fxParticles = new( StringComparer.OrdinalIgnoreCase );
		if ( Game is not { } game || game.Decls.Entities.GetValueOrDefault( (Definition ?? "").ToLowerInvariant() ) is not { } entity )
			return;
		string Key( string key ) => game.Decls.ValueOf( entity, key );
		foreach ( var name in WeaponDecls.WithPrefix( game.Decls, entity, "weapon_particle" ).Values )
		{
			if ( string.IsNullOrWhiteSpace( name ) )
				continue;
			fxParticles[name] = new FxParticle
			{
				Joint = Key( $"{name}_joint" ),
				Smoke = int.TryParse( Key( $"{name}_smoke" )?.Trim(), out int smoke ) && smoke != 0,
				Particle = Key( $"{name}_particle" ),
			};
		}
		foreach ( var name in WeaponDecls.WithPrefix( game.Decls, entity, "weapon_light" ).Values )
		{
			if ( string.IsNullOrWhiteSpace( name ) )
				continue;
			fxLights[name] = new FxLight
			{
				Joint = Key( $"{name}_joint" ),
				Shader = Key( $"{name}_shader" ),
				Radius = float.TryParse( Key( $"{name}_radius" )?.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float radius ) ? radius : 0,
			};
		}
	}

	void Weapons.IWeaponWorld.WeaponLight( string name, bool on ) => WeaponFxLight( name, on );
	void Weapons.IWeaponWorld.WeaponParticle( string name, bool on ) => WeaponFxParticle( name, on );
	void Weapons.IWeaponWorld.WeaponSmoke( bool on ) => WeaponFxSmoke( on );

	/// <summary><c>startWeaponLight</c> / <c>stopWeaponLight</c>.</summary>
	void WeaponFxLight( string name, bool on )
	{
		ReadWeaponFx();
		if ( name is null || !fxLights.TryGetValue( name, out var light ) )
			return;
		light.On = on;
		if ( !on && light.Light.IsValid() )
		{
			light.Light.Enabled = false;
			if ( light.Record.IsValid() )
				light.Record.Enabled = false;
		}
	}

	/// <summary><c>startWeaponParticle</c> / <c>stopWeaponParticle</c>.</summary>
	void WeaponFxParticle( string name, bool on )
	{
		ReadWeaponFx();
		if ( name is null || !fxParticles.TryGetValue( name, out var particle ) )
			return;
		particle.On = on;
		particle.StartMs = on ? Doom3ParticleSystem.SmokeNow : 0;
		if ( on && particle.Smoke )
			particle.PreviousMs = Doom3ParticleSystem.StartSmoke( particle.StartMs );
		if ( particle.Model.IsValid() )
			particle.Model.GameObject.Enabled = on && !particle.Smoke;
	}

	/// <summary><c>startWeaponSmoke</c> / <c>stopWeaponSmoke</c>: the muzzle smoke's start time now, or cleared.</summary>
	void WeaponFxSmoke( bool on )
	{
		if ( on )
			StartSmoke();
		else
			smokeStartMs = 0;
	}

	/// <summary>A joint of the view model in first person, else of the world model, if it has it.</summary>
	bool FxJoint( string joint, out Transform transform )
	{
		transform = default;
		if ( string.IsNullOrEmpty( joint ) )
			return false;
		bool firstPerson = !IsProxy && Holder is PlayerController { ThirdPerson: false };
		var model = firstPerson && ViewModel.IsValid() ? ViewModel : WorldModel;
		return model.IsValid() && model.GetComponent<SkinnedModelRenderer>( true ) is { } renderer && renderer.TryGetBoneTransform( joint, out transform );
	}

	/// <summary>Each frame: on particles let go or placed, on lights placed and coloured.</summary>
	void UpdateWeaponFx()
	{
		if ( Application.IsDedicatedServer || Game is not { } game )
			return;
		using var _ = ScopeWeaponFx.Start();
		if ( nozzleGlow >= 0 )
			UpdateNozzleGlow( game );
		UpdateGrabberBeam( game );
		if ( fxLights is null )
			return;
		bool shown = IsHeld && IsActive;
		foreach ( var particle in fxParticles.Values )
		{
			if ( !particle.On || particle.Particle is null )
				continue;
			Transform at = default;
			bool placed = shown && FxJoint( particle.Joint, out at );
			if ( particle.Smoke )
			{
				if ( !placed || Doom3ParticleSystem.Get( Scene ) is not { } system )
				{
					particle.PreviousMs = Doom3ParticleSystem.SmokeNow;
					continue;
				}
				// Done: off, as the game turns it off when the smoke system is through with it
				if ( !system.EmitSmoke( game, particle.Particle, particle.StartMs, ref particle.PreviousMs, System.Random.Shared.Float( 0, 1 ), at.Position, at.Rotation ) )
					particle.On = false;
				continue;
			}
			if ( !particle.Model.IsValid() )
			{
				var go = new GameObject( GameObject, false, $"weapon particle {particle.Particle}" ) { NetworkMode = NetworkMode.Never };
				go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
				particle.Model = go.AddComponent<Doom3Particles>();
				particle.Model.Mount = Mount;
				particle.Model.Particle = particle.Particle;
			}
			particle.Model.GameObject.Enabled = placed;
			// Its cycles start when it's turned on: parm 4 is minus the start time (dhewm3 -game d3xp, playtest2 dh\grabp_out:
			// grabber_upper's parms 1 1 1 1 -2.516 0 ... from an attack at 2.516 s, stage ages from 0), on the clock the
			// system is drawn by (the scene's: no Clock, no entity).
			particle.Model.TimeOffset = -particle.StartMs * 0.001f;
			if ( placed )
				particle.Model.WorldTransform = at;
		}
		foreach ( var light in fxLights.Values )
		{
			if ( !light.On )
				continue;
			if ( !shown || !FxJoint( light.Joint, out var at ) )
			{
				if ( light.Light.IsValid() )
					light.Light.Enabled = false;
				continue;
			}
			if ( !light.Light.IsValid() )
				MakeFxLight( game, light );
			DrawFxLight( light, at );
		}
	}

	/// <summary>A weapon light's engine light and record, as the muzzle light's (<see cref="LightFlash"/>).</summary>
	void MakeFxLight( IdTech4Mount mount, FxLight light )
	{
		var go = new GameObject( GameObject, true, $"weapon light {light.Shader}" ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
		light.Light = go.AddComponent<PointLight>();
		var material = light.Shader is null ? null : mount.Decls.FindDeclaredMaterial( light.Shader );
		// No shadows: dhewm3's light dumps give every grabber light and the plasma gun's nozzle glow no_shadows (which of the
		// dll's flag writes does it isn't read)
		light.Light.Shadows = false;
		light.Light.Radius = new Vector3( light.Radius ).Length;
		light.Stage = Doom3Light.LightStage( material );
		light.Record = go.AddComponent<Doom3LightRecord>( false );
		var (image, falloff) = MapBuilder.RecordImages( mount, light.Shader is null ? null : mount.Decls.FindMaterial( light.Shader ), false, fxImages );
		light.Record.Image = image?.Index ?? -1;
		light.Record.FalloffImage = falloff?.Index ?? -1;
		light.Record.Repeat = Doom3LightRecord.RepeatOf( light.Stage, material );
		var planes = LightPlanes.Point( new Vector3( MathF.Max( light.Radius, 0.001f ) ) );
		(light.Record.S, light.Record.T, light.Record.Q, light.Record.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
	}

	/// <summary>
	/// The plasma gun's nozzle glow light (base gamex86.dll UpdateNozzleFx 0x100A1A70, keys read at 0x100A451D..0x100A464D),
	/// for a weapon with <c>nozzleFx</c> whose view model has a <c>ventLight</c> joint (0x100A40F5): a point light there
	/// (GetGlobalJointTransform with the view flag), <c>nozzleGlowRadius</c> (default 10) on all three axes, material
	/// <c>mtr_nozzleGlowShader</c>, made the first time with parm 3 = 1 and parm 4 = minus that time, and every frame parms 0
	/// to 2 = <c>nozzleGlowColor</c> (default 1 1 1) × parm 5, which ramps from 0 to 1 over <c>nozzleFxFade</c> ms after
	/// each shot and is 1 otherwise: the glow is on at full while the gun is out and dips at each shot. <c>nozzleGlowOffset</c>
	/// isn't read by the game. Only where the script runs (the owner's view): the world model has no such joint.
	/// </summary>
	void UpdateNozzleGlow( IdTech4Mount game )
	{
		bool live = nozzleGlow >= 0 && Doom3ParticleSystem.SmokeNow - nozzleGlowAt < 250 && IsHeld && IsActive;
		if ( !live || !FxJoint( "ventLight", out var at ) )
		{
			if ( nozzleLight?.Light.IsValid() == true )
				nozzleLight.Light.Enabled = false;
			return;
		}
		var world = (Weapons.IWeaponWorld)this;
		if ( nozzleLight is null || !nozzleLight.Light.IsValid() )
		{
			nozzleLight = new FxLight
			{
				Shader = world.Key( "mtr_nozzleGlowShader" ),
				Radius = float.TryParse( world.Key( "nozzleGlowRadius" )?.Trim() ?? "10", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float radius ) ? radius : 10,
			};
			MakeFxLight( game, nozzleLight );
			nozzleLight.Parms[3] = 1;
			nozzleLight.Parms[4] = -FlashNowMs * 0.001f;
		}
		var glow = Vector3.One;
		if ( world.Key( "nozzleGlowColor" ) is { } text )
		{
			var parts = text.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			for ( int i = 0; i < 3 && i < parts.Length; i++ )
				glow[i] = float.TryParse( parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v ) ? v : 0;
		}
		(nozzleLight.Parms[0], nozzleLight.Parms[1], nozzleLight.Parms[2]) = (glow.x * nozzleGlow, glow.y * nozzleGlow, glow.z * nozzleGlow);
		DrawFxLight( nozzleLight, at );
	}

	/// <summary>A weapon light placed and coloured from its stage and parms now.</summary>
	void DrawFxLight( FxLight light, Transform at )
	{
		light.Light.WorldTransform = at;
		if ( light.Record.IsValid() )
		{
			light.Record.Enabled = true;
			light.Record.Rewrite();
		}
		var color = Doom3Light.StageColor( light.Stage, FlashNowMs * 0.001f, light.Parms, Doom3ScriptSystem.Get( Scene )?.GlobalParms );
		light.Light.LightColor = new Color( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
		light.Light.Enabled = color.x > 0 || color.y > 0 || color.z > 0;
	}

	/// <summary>
	/// The grabber's beam (d3xp gamex86.dll), from the holder's weapon to what it holds, while it holds something.
	/// </summary>
	/// <remarks>
	/// The grabber makes two idBeam entities, hidden (<c>start_off</c>), the first time it grabs (0x1004C9A5..0x1004CACE):
	/// an end one, and a start one that targets it with <c>width</c> "6", <c>skin</c>
	/// <c>textures/smf/flareSizeable</c>, <c>_color</c> "0.0235 0.843 0.969 0.2" and shader parm 6 = 1. StartDrag shows both
	/// (0x1004CBFD..0x1004CC18) and StopDrag hides them (0x1004BF9E..0x1004BFB9), so it shows only while something is held,
	/// not while searching. Each frame while holding (0x1004C400): the end at the middle of the held object's bounds, the
	/// start at the joint <c>particle_upper</c> of the holder's weapon (0x1004C4E2..0x1004C558; at the holder's origin if
	/// it has no such joint).
	/// <para>
	/// dhewm3 (-game d3xp, test room, holding a carton box; scratch p2close3\r4\beam): from the owner's eye the beam leaves
	/// the view model's barrel; from a camera at the side it runs from the gun to the box. Inferred: the "weapon" there is the
	/// view weapon (its animator), so the owner's beam starts at the view model's joint; other players don't have the
	/// holder's view model here, so theirs starts at the world model's <c>particle_upper</c>. The d3xp data has no skin of
	/// that name: drawn with the material of that name, whose textures match the cyan beam in the captures. The beam is drawn
	/// as the BFG's (the same <c>_beam</c> model), with parm 11 its width. Every machine draws it from the synced held object,
	/// so other players and late joiners see it too.
	/// </para>
	/// </remarks>
	void UpdateGrabberBeam( IdTech4Mount game )
	{
		var held = GrabbedObject;
		Transform at = default;
		bool show = held.IsValid() && IsHeld && IsActive && FxJoint( "particle_upper", out at );
		if ( !show )
		{
			grabBeam?.Clear();
			return;
		}
		if ( grabBeam is null )
		{
			if ( game.Decls.FindDeclaredMaterial( "textures/smf/flareSizeable" ) is not { } declared )
				return;
			grabBeam = new Doom3BeamDraw( Scene.SceneWorld, game, declared, GrabBeamParms );
		}
		grabBeamTargets[0] = held;
		grabBeam.Set( at.Position, grabBeamTargets, GrabBeamWidth );
	}

	/// <summary>Everything off and gone (put away, removed, another weapon def).</summary>
	void ClearWeaponFx()
	{
		RestoreHeldContents();
		grabBeam?.Remove();
		grabBeam = null;
		if ( nozzleLight?.Light.IsValid() == true )
			nozzleLight.Light.GameObject.Destroy();
		nozzleLight = null;
		nozzleGlow = -1;
		foreach ( var light in fxLights?.Values ?? Enumerable.Empty<FxLight>() )
			if ( light.Light.IsValid() )
				light.Light.GameObject.Destroy();
		foreach ( var particle in fxParticles?.Values ?? Enumerable.Empty<FxParticle>() )
			if ( particle.Model.IsValid() )
				particle.Model.GameObject.Destroy();
		fxLights = null;
		fxParticles = null;
		fxFor = null;
		fxImages.Clear();
	}
}
