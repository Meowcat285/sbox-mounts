using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Draws the particles of one stage of a Doom 3 particle system, which <see cref="ParticleSim"/> works out each frame.
/// Two ways, chosen per stage by its material:
/// <list type="bullet">
/// <item>The engine's own particles (a <see cref="ParticleEffect"/> with a <see cref="ParticleSpriteRenderer"/>), for
/// stages that face the camera and whose material is one plain image, added or blended by its alpha, with a vertex
/// colour or none: the mount emits a particle for each of the game's and sets its place, size, angle and colour every
/// frame; the effect itself moves nothing (no speed, no forces, nothing applied, a life that doesn't end).</item>
/// <item>The mount's own quads, drawn with the stage's material through the mount's shader (a scene object of its own,
/// translucent), for everything the sprite renderer can't do: aimed strips, flat (x/y/z) orientations, animation
/// frames, materials with several stages, moving texture coordinates, heat haze, lit materials, and blends other than
/// added or alpha (the darkening smoke).</item>
/// </list>
/// </summary>
public sealed class Doom3ParticleDraw : IDisposable
{
	public ParticleStage Stage { get; }

	/// <summary>The box the game culls the stage by (<see cref="ParticleSim.Bounds"/>).</summary>
	internal BBox Box { get; }

	public bool IsNative => effect is not null;

	readonly IdTech4Mount mount;
	readonly GameObject owner;

	// The engine's particles
	GameObject holder;
	ParticleEffect effect;
	ParticleSpriteRenderer sprite;
	bool additive;
	float addExponent = 2.2f;
	Vector4 stageColor = Vector4.One;
	bool usesVertexColor = true;
	readonly List<ParticleBillboard> billboards = [];

	// The mount's quads
	Doom3ParticleMesh mesh;

	static readonly Dictionary<ParticleStage, BBox> bounds = [];

	/// <summary>The stages' boxes go, as a mount whose decls they're of is shut down; the other mount's are worked out again.</summary>
	internal static void Forget()
	{
		lock ( bounds )
			bounds.Clear();
	}

	/// <summary>Profiler scope for handing a stage's particles to its draw, per stage per frame.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeSet = new( "Doom3ParticleDraw.Set" );

	/// <summary>
	/// Tests only (set by reflection from <c>run_csharp</c>): 0 as chosen, 1 every stage drawn by the mount's quads; draws
	/// made before a change keep their way.
	/// </summary>
	internal static int DebugWay { get; set; }

	/// <summary>Tests only: 1 hides the stages drawn by the engine's particles, 2 those drawn by the mount's quads.</summary>
	internal static int DebugHide { get; set; }

	/// <summary>
	/// The power the game's colours of added stages are raised to for the engine's linear blending, by both ways of drawing
	/// (the sprites' texture and colours, the quads' shader through its <c>Doom3AddExponent</c>). The game adds in its 8-bit
	/// framebuffer (gamma space): what's there plus the particle, clamped. Linear blending can't do that for every case:
	/// the power that gives the game's result depends on what's underneath (other particles included), 2.2 for a particle
	/// alone on black, less the more there is below it. Settable for tests (by reflection); draws made before a change keep theirs.
	/// </summary>
	internal static float AddExponent { get; set; } = 1.5f;

	internal Doom3ParticleDraw( IdTech4Mount mount, GameObject owner, ParticleStage stage )
	{
		this.mount = mount;
		this.owner = owner;
		Stage = stage;
		Box = BoundsOf( stage );
		var decl = mount.Decls.FindMaterial( stage.Material );
		if ( decl is null || decl.IsInvisible )
			return;
		if ( DebugWay != 1 && NativeStage( stage, decl ) is { } drawn && mount.FindParticleTexture( drawn.Image, drawn.Source == BlendFactor.One, drawn.Source == BlendFactor.One ? AddExponent : 2.2f ) is { } texture )
			MakeNative( drawn, texture );
		else if ( mount.FindMaterial( decl.Name ) is { } material )
		{
			mesh = new Doom3ParticleMesh( owner.Scene.SceneWorld, material, stage, material.GetFeature( "F_TRANSLUCENT" ) != 0, decl.ReadsScreen, decl.Deform == DeformKind.Sprite );
			// Added the same way as the sprites add (see AddExponent); anything else as the shader turns it
			if ( OnlyAdds( decl ) )
				mesh.AddExponent = AddExponent;
			// The declaration as written: FindMaterial's has the default parms folded in (boomboom's condition read time < 1)
			if ( mount.Decls.FindDeclaredMaterial( stage.Material ) is { HasParms: true } declared )
				parmDecl = declared;
		}
	}

	/// <summary>
	/// The stage's material when it reads the parms of what it's drawn on, which its quads are then drawn with as a
	/// <see cref="LiveMaterial"/> of this draw's own (<see cref="SetParms"/>).
	/// </summary>
	/// <remarks>
	/// The game draws a <c>.prt</c> model's quads with its render entity's parms and the view's time: dhewm3's particle trace
	/// of the BFG overcharge gives <c>bigexplosion</c>'s stages parms 1 1 1 1 -4.016 at view time
	/// 4016, so its fireball material <c>models/weapons/rocketlauncher/boomboom</c>, shown while
	/// <c>( time + parm4 ) * 1 &lt; 1.0</c>, draws for the first second. Drawn with the shared material (parm 4 at 0, the
	/// scene's time) the fireball never shows. Seven stage materials of the two games' particles read parms (14 uses:
	/// boomboom in bigexplosion, hugeexplosion and tankexplosion; duffybolt, duffyboltfade, grabber1, grabber2 by parm 5;
	/// p_lightning6 by parms 0-2 and 4; vp2 by 3).
	/// </remarks>
	MaterialDecl parmDecl;
	LiveMaterial live;
	readonly float[] liveParms = new float[Expression.ParmCount];
	float liveOffset;

	/// <summary>
	/// How far the time offset may drift before the live material is given it again, as <see cref="Doom3ModelParms"/>'s.
	/// </summary>
	const float TimeOffsetSlack = 0.02f;

	/// <summary>
	/// The parms of the system it belongs to and the offset that makes its material's time the system's clock (seconds,
	/// the clock less the scene's time), for a stage whose material reads parms; does nothing for the others.
	/// </summary>
	void SetParms( float[] parms, float timeOffset )
	{
		if ( parmDecl is null || parms is null || mesh is null )
			return;
		bool changed = live is null || MathF.Abs( timeOffset - liveOffset ) >= TimeOffsetSlack;
		for ( int i = 0; i < liveParms.Length; i++ )
		{
			float value = i < parms.Length ? parms[i] : Expression.DefaultParm( i );
			if ( liveParms[i] != value )
			{
				liveParms[i] = value;
				changed = true;
			}
		}
		if ( !changed )
			return;
		liveOffset = timeOffset;
		if ( live is null )
		{
			live = LiveMaterial.Build( mount, parmDecl, liveParms, timeOffset );
			mesh.Material = live.Material;
		}
		else if ( live.Update( mount, parmDecl, liveParms, timeOffset ) )
			mesh.Material = live.Material;
	}

	/// <summary>Whether every stage of the material that's drawn is added (<c>gl_one, gl_one</c>).</summary>
	static bool OnlyAdds( MaterialDecl decl )
	{
		var drawn = decl.Stages.Where( x => !x.IsOff ).ToList();
		return drawn.Count > 0 && drawn.All( x => x.Source == BlendFactor.One && x.Dest == BlendFactor.One );
	}

	/// <summary>
	/// The one stage of a material the engine's sprites can draw as the game does, or null: not lit, no program, no
	/// texture matrix, no alpha test, always on, colours that don't change, and added (<c>gl_one, gl_one</c>) or blended by
	/// its alpha (<c>gl_src_alpha, gl_one_minus_src_alpha</c>), for a stage that faces the camera without animation frames.
	/// </summary>
	internal static MaterialStage NativeStage( ParticleStage stage, MaterialDecl decl )
	{
		if ( stage.Orientation != ParticleOrientation.View || stage.AnimationFrames > 1 )
			return null;
		if ( decl.IsLit || decl.Deform != DeformKind.None || decl.ReadsScreen )
			return null;
		var drawn = decl.Stages.Where( x => !x.IsOff ).ToList();
		if ( drawn.Count != 1 )
			return null;
		var s = drawn[0];
		if ( s.Kind != StageKind.Ambient || s.Program is not null || s.Image is null || s.Image.IsBuiltIn || !s.Matrix.IsIdentity || s.AlphaTest is not null
			|| !s.Condition.Is( 1 ) || s.TexGen != TexGen.Explicit || s.Cube is not null || s.IsVideo || s.Color.Any( x => !x.IsConstant ) )
			return null;
		bool add = s.Source == BlendFactor.One && s.Dest == BlendFactor.One;
		bool blend = s.Source == BlendFactor.SourceAlpha && s.Dest == BlendFactor.InverseSourceAlpha;
		return add || blend ? s : null;
	}

	void MakeNative( MaterialStage drawn, Texture texture )
	{
		additive = drawn.Source == BlendFactor.One;
		addExponent = additive ? AddExponent : 2.2f;
		usesVertexColor = drawn.VertexColor == VertexColorMode.Modulate;
		stageColor = new Vector4( drawn.Color[0].Initial, drawn.Color[1].Initial, drawn.Color[2].Initial, drawn.Color[3].Initial );
		if ( drawn.VertexColor == VertexColorMode.Inverse )
		{
			// Not a case any particle material has (survey): leave it to the quads
			return;
		}

		holder = new GameObject( owner, false, $"stage {Stage.Material}" );
		holder.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		holder.NetworkMode = NetworkMode.Never;
		// The engine batches every sprite renderer with the same flags and tags into one scene object, sorted among what's
		// translucent by the box around all of them, and keeps each batch for good once made. A tag per stage and 1024-unit
		// cell of the world keeps batches local enough to sort, and their number bounded (a tag per draw would make a new batch
		// per detonation, which never goes away).
		var cell = owner.WorldPosition / 1024;
		holder.Tags.Add( "particles", $"doom3prt_{(uint)HashCode.Combine( Stage.Material, mount.Decls.Particles.Count, (int)MathF.Floor( cell.x ), (int)MathF.Floor( cell.y ), (int)MathF.Floor( cell.z ), Stage.GetHashCode() ):x}" );
		effect = holder.AddComponent<ParticleEffect>();
		// Only the engine's emitter components read MaxParticles; Emit itself always adds one (ParticleEffect.Emit). A smoke
		// decl's draw is shared by every emitter of the decl, so no count of the stage's bounds it: left at no limit.
		effect.MaxParticles = int.MaxValue;
		// Emit puts a particle with a start delay aside instead of into Particles; none here
		effect.StartDelay = 0;
		effect.Lifetime = 1e9f;
		effect.ApplyColor = false;
		effect.ApplyAlpha = false;
		effect.ApplyShape = false;
		effect.ApplyRotation = false;
		effect.StartVelocity = 0;
		effect.Damping = 0;
		effect.Collision = false;
		effect.Force = false;
		effect.LocalSpace = 0;

		sprite = holder.AddComponent<ParticleSpriteRenderer>();
		sprite.Sprite = Sprite.FromTexture( texture );
		sprite.Additive = additive;
		sprite.Opaque = false;
		sprite.Lighting = false;
		sprite.Shadows = false;
		sprite.Scale = 1;
		sprite.FogStrength = 0;
		sprite.Alignment = ParticleSpriteRenderer.BillboardAlignment.LookAtCamera;
		sprite.SortMode = ParticleSpriteRenderer.ParticleSortMode.ByDistance;
		holder.Enabled = true;
	}

	/// <summary>
	/// What one of the game's colour bytes is in the engine's linear blending, as the mount's shader turns them
	/// (<c>ToLinear</c>): the inverse of the sRGB encoding the engine puts its picture through, so the byte shown is the
	/// game's (a power of 2.2 showed faint smoke near black: 0.06 as 7/255 instead of 15).
	/// </summary>
	static float Linear( float gamma )
	{
		gamma = Math.Max( gamma, 0 );
		return gamma <= 0.04045f ? gamma / 12.92f : MathF.Pow( (gamma + 0.055f) / 1.055f, 2.4f );
	}

	/// <summary>The box the game culls a stage by (<see cref="ParticleSim.Bounds"/>), worked out once per stage.</summary>
	internal static BBox BoundsOf( ParticleStage stage )
	{
		lock ( bounds )
		{
			if ( !bounds.TryGetValue( stage, out var box ) )
				bounds[stage] = box = ParticleSim.Bounds( stage );
			return box;
		}
	}

	/// <summary>
	/// The decl's <c>depthHack</c> as Doom3.exe uses it (0x4c8bc6): a model with one gets
	/// <c>modelDepthHack = depthHack * (1 - z)</c>, z being its origin's depth on screen, which the back end subtracts from
	/// the projection's depth term. With the game's infinite far plane that draws the model as deep as if it were nearer by
	/// a factor of <c>d / (d + depthHack)</c>, d being its origin's distance along the view: about <c>depthHack</c> units
	/// nearer, so particles that poke into walls and grates aren't cut by them. Done here by moving every particle toward
	/// the camera by that factor and shrinking it by the same, which looks the same from the camera but sorts nearer.
	/// Gives the factor, 1 for none.
	/// </summary>
	internal static float DepthHackScale( float depthHack, Vector3 origin, Vector3 eye, Vector3 forward )
	{
		if ( depthHack <= 0 )
			return 1;
		float d = Vector3.Dot( origin - eye, forward );
		return d > 1 ? d / (d + depthHack) : 1;
	}

	/// <summary>Take this frame's particles, in the space of <paramref name="entity"/>; <paramref name="depthHack"/> is the decl's.</summary>
	// parms: the system's parms 0 to 11, for a stage whose material reads them (null: the material's own); timeOffset with
	// them: the system's clock less the scene's time, in seconds.
	internal void Set( List<ParticleGen> particles, Transform entity, in ParticleContext context, float depthHack = 0, float[] parms = null, float timeOffset = 0 )
	{
		using var profile = ScopeSet.Start();
		if ( mesh is not null )
		{
			if ( DebugHide == 2 )
				mesh.Clear();
			else
			{
				SetParms( parms, timeOffset );
				mesh.Set( particles, entity, context, depthHack, owner.Scene.Camera );
			}
			return;
		}
		if ( effect is null )
			return;
		if ( DebugHide == 1 )
		{
			Clear();
			return;
		}
		if ( !holder.Enabled )
			holder.Enabled = true;

		billboards.Clear();
		foreach ( var g in particles )
		{
			if ( ParticleSim.Billboard( Stage, g, context, out var b ) )
				billboards.Add( b );
		}
		var list = effect.Particles;
		while ( list.Count > billboards.Count )
			effect.Terminate( list[^1] );
		// Bounded rather than until the list is full, in case a particle ever doesn't land in it
		for ( int missing = billboards.Count - list.Count; missing > 0; missing-- )
			effect.Emit( entity.Position, 0 );
		int drawn = Math.Min( list.Count, billboards.Count );

		float hack = 1;
		var eye = Vector3.Zero;
		if ( depthHack > 0 && owner.Scene.Camera is { } camera )
		{
			eye = camera.WorldPosition;
			hack = DepthHackScale( depthHack, entity.Position, eye, camera.WorldRotation.Forward );
		}
		for ( int i = 0; i < drawn; i++ )
		{
			var b = billboards[i];
			var p = list[i];
			var position = entity.PointToWorld( b.Origin );
			p.Position = hack == 1 ? position : eye + (position - eye) * hack;
			p.Velocity = Vector3.Zero;
			// The engine's quad is Size across; the game's is twice its size (the corners are size away from the middle).
			p.Size = new Vector3( b.Width * 2 * hack, b.Height * 2 * hack, 1 );
			p.Angles = new Angles( 0, 0, b.Angle );
			float r = b.Color.r / 255f, gr = b.Color.g / 255f, bl = b.Color.b / 255f, a = b.Color.a / 255f;
			if ( !usesVertexColor )
				(r, gr, bl, a) = (1, 1, 1, 1);
			r *= stageColor.x; gr *= stageColor.y; bl *= stageColor.z; a *= stageColor.w;
			p.Color = additive
				? new Color( MathF.Pow( r, addExponent ), MathF.Pow( gr, addExponent ), MathF.Pow( bl, addExponent ), 1 )
				: new Color( Linear( r ), Linear( gr ), Linear( bl ), a );
			p.Alpha = 1;
		}
	}

	/// <summary>Nothing of it is drawn (it's out of sight or done).</summary>
	public void Clear()
	{
		if ( mesh is not null )
			mesh.Clear();
		if ( effect is not null )
		{
			var list = effect.Particles;
			while ( list.Count > 0 )
				effect.Terminate( list[^1] );
			// Not stepped by the engine while there's nothing of it
			if ( holder.IsValid() && holder.Enabled )
				holder.Enabled = false;
		}
	}

	public void Dispose()
	{
		mesh?.Delete();
		mesh = null;
		live?.Release();
		live = null;
		holder?.Destroy();
		holder = null;
		effect = null;
	}
}

/// <summary>
/// One stage's quads, made each time it's drawn for the camera drawing it (so they face whichever camera that is) with the
/// stage's material, through the mount's shader. Translucent by its flags, since the engine sorts a custom object by those
/// and not by what it draws with.
/// </summary>
internal sealed class Doom3ParticleMesh : SceneCustomObject
{
	Material material;
	readonly ParticleStage stage;

	/// <summary>What its quads are drawn with: the stage's material, or a live one with its system's parms.</summary>
	public Material Material
	{
		set => material = value;
	}
	ParticleGen[] particles = [];
	int count;
	Transform entity;
	ParticleContext context;
	readonly List<ParticleVertex> quads = [];
	readonly List<Vertex> vertices = [];

	/// <summary>
	/// How far from where they were let go its particles are drawn. Its box is made of this and not of the stage's box in the
	/// game: what the game culls a system by is tested before (<see cref="Doom3Particles.Frame"/>), and smoke it never culls (its
	/// surfaces' boxes reach 99999 every way, gamex86.dll 0x10095c41), so the engine may hide only what nobody would see.
	/// </summary>
	readonly float reach;

	/// <summary>
	/// Whether its material reads the screen (<c>_currentRender</c>: heat haze). The game copies the screen for such a surface
	/// when it's drawn, after what came before it (the earlier stages of the same explosion included), so it's copied here, just
	/// before the quads are drawn (rocketexplosion's <c>textures/sfx/vpring3</c>). The engine's own copy
	/// (<c>Flags.WantsFrameBufferCopy</c>) is made once a view, for the first that reads it, and would miss those stages.
	/// </summary>
	readonly bool readsScreen;

	/// <summary>
	/// Whether its material is <c>deform sprite</c> (53 stages of the games' particles: grabber_upper, the imp's and other
	/// fireballs, monster spawn-ins, bubbles): its quads then carry the sprite's corners as a model's do.
	/// </summary>
	/// <remarks>
	/// The game turns every four vertices of a surface with such a material into a sprite
	/// (<see cref="Formats.Deform.Sprites"/>, <c>Doom3.exe</c> 0x4C2460), a particle system's quads included; the surface
	/// shader does that from what the vertices carry where the normal and tangent are. Drawn with the camera's normal and
	/// tangent (w 1), the shader reads every vertex as the first corner: the quad moves by one offset and all four of its
	/// corners take the first corner's texture coordinate, so it draws one texel of the picture, which is next to nothing
	/// (grabber_upper: 6 pixels changed with it on or off; dhewm3 draws it).
	/// </remarks>
	readonly bool sprites;

	float depthHack;

	/// <summary>Profiler scope for building and drawing the quads, on the render thread.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeRender = new( "Doom3ParticleMesh.Render" );

	/// <summary>Profiler scope for copying the screen for a stage that reads it (heat haze), on the render thread.</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeGrab = new( "Doom3ParticleMesh.Grab" );

	public Doom3ParticleMesh( SceneWorld world, Material material, ParticleStage stage, bool translucent, bool readsScreen = false, bool sprites = false ) : base( world )
	{
		this.material = material;
		this.stage = stage;
		this.readsScreen = readsScreen;
		this.sprites = sprites;
		reach = ParticleSim.Reach( stage );
		Flags.IsTranslucent = translucent;
		Flags.IsOpaque = !translucent;
		Flags.CastShadows = false;
		RenderingEnabled = false;
	}

	/// <summary>The power its colour is raised to on the way out (the shader's <c>Doom3AddExponent</c>); 2.2 is the shader's own.</summary>
	public float AddExponent { get; set; } = 2.2f;

	/// <param name="camera">The scene's camera: its depth hack moves the quads toward it (<see cref="RenderSceneObject"/>), so the box takes that in too.</param>
	public void Set( List<ParticleGen> list, Transform transform, in ParticleContext ctx, float hack, CameraComponent camera = null )
	{
		depthHack = hack;
		if ( particles.Length < list.Count )
			particles = new ParticleGen[Math.Max( list.Count, particles.Length * 2 )];
		list.CopyTo( particles );
		count = list.Count;
		entity = transform;
		context = ctx;
		RenderingEnabled = count > 0;
		if ( count > 0 )
		{
			// Smoke's particles each keep the place they were let go from (in the world, the entity being none)
			var last = particles[0].Origin;
			var box = BBox.FromPositionAndSize( last, reach * 2 );
			for ( int i = 1; i < count; i++ )
			{
				var origin = particles[i].Origin;
				if ( origin == last )
					continue;
				last = origin;
				box = box.AddBBox( BBox.FromPositionAndSize( origin, reach * 2 ) );
			}
			var bounds = Transformed( box, transform );
			// The quads are drawn moved toward the camera by the depth hack (as far as the box of what's drawn for it goes)
			if ( hack > 0 && camera is not null )
			{
				var eye = camera.WorldPosition;
				float scale = Doom3ParticleDraw.DepthHackScale( hack, transform.Position, eye, camera.WorldRotation.Forward );
				if ( scale < 1 )
					bounds = bounds.AddBBox( new BBox( eye + (bounds.Mins - eye) * scale, eye + (bounds.Maxs - eye) * scale ) );
			}
			Bounds = bounds;
		}
	}

	// The box around the transformed corners, without BBox.Corners' iterator (which allocates every frame).
	static BBox Transformed( BBox box, Transform transform ) => box.Transform( transform );

	public void Clear()
	{
		count = 0;
		RenderingEnabled = false;
	}

	public override void RenderSceneObject()
	{
		if ( count == 0 || material is null )
			return;
		using var profile = ScopeRender.Start();
		var ctx = context;
		var inverse = entity.Rotation.Inverse;
		var camera = Graphics.CameraRotation;
		ctx.ViewForward = inverse * camera.Forward;
		ctx.ViewLeft = inverse * camera.Left;
		ctx.ViewUp = inverse * camera.Up;
		ctx.ViewOrigin = entity.PointToLocal( Graphics.CameraPosition );

		quads.Clear();
		for ( int i = 0; i < count; i++ )
			ParticleSim.Create( stage, particles[i], ctx, quads );
		if ( quads.Count == 0 )
			return;

		vertices.Clear();
		var normal = -camera.Forward;
		var tangent = new Vector4( camera.Left, 1 );
		var eye = Graphics.CameraPosition;
		float hack = Doom3ParticleDraw.DepthHackScale( depthHack, entity.Position, eye, camera.Forward );
		for ( int q = 0; q + 3 < quads.Count; q += 4 )
		{
			var v0 = ToVertex( quads[q], normal, tangent, eye, hack );
			var v1 = ToVertex( quads[q + 1], normal, tangent, eye, hack );
			var v2 = ToVertex( quads[q + 2], normal, tangent, eye, hack );
			var v3 = ToVertex( quads[q + 3], normal, tangent, eye, hack );
			if ( sprites )
			{
				// As Formats.Deform.Sprites and SpriteIndices for a model: each corner in order (1 to 4) with the way to the
				// middle, the way from the first corner to the middle (the size), and the game's triangles (0, 1, 2), (0, 2, 3)
				var middle = (v0.Position + v1.Position + v2.Position + v3.Position) / 4;
				var first = middle - v0.Position;
				v0 = AsCorner( v0, middle, 1, first );
				v1 = AsCorner( v1, middle, 2, first );
				v2 = AsCorner( v2, middle, 3, first );
				v3 = AsCorner( v3, middle, 4, first );
				vertices.Add( v0 ); vertices.Add( v1 ); vertices.Add( v2 );
				vertices.Add( v0 ); vertices.Add( v2 ); vertices.Add( v3 );
				continue;
			}
			vertices.Add( v0 ); vertices.Add( v1 ); vertices.Add( v2 );
			vertices.Add( v1 ); vertices.Add( v3 ); vertices.Add( v2 );
		}
		if ( readsScreen )
		{
			// What's been drawn so far in this view, the size of the view, as the shader's haze wants it
			using ( ScopeGrab.Start() )
				Graphics.GrabFrameTexture( Doom3FogLights.ScreenAttribute, Graphics.Attributes );
		}
		Graphics.Attributes.Set( "Doom3AddExponent", AddExponent );
		// The quads are nearer than the game's by the depth hack; heat haze bends by the true distance
		Graphics.Attributes.Set( "Doom3DepthScale", hack );
		Graphics.Draw( vertices, vertices.Count, material );
		// Back to the shader's own for anything else drawn with these attributes
		Graphics.Attributes.Set( "Doom3AddExponent", 2.2f );
		Graphics.Attributes.Set( "Doom3DepthScale", 1f );
	}

	static Vertex AsCorner( Vertex v, Vector3 middle, int corner, Vector3 first )
	{
		v.Tangent = new Vector4( middle - v.Position, corner );
		v.Normal = first;
		return v;
	}

	Vertex ToVertex( in ParticleVertex v, Vector3 normal, Vector4 tangent, Vector3 eye, float hack ) => new( eye + (entity.PointToWorld( v.Position ) - eye) * hack )
	{
		Normal = normal,
		Tangent = tangent,
		TexCoord0 = new Vector4( v.St.x, v.St.y, 0, 0 ),
		Color = v.Color,
	};
}
