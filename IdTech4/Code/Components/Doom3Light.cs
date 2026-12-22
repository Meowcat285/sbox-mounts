using IdTech4.Formats;
using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// What the game's idLight does at run time, on a map light's object (beside its engine <see cref="Light"/>): its levels
/// and being on or off, its colour and its twelve shader parms (the renderLight's), fades, its radius and material, and
/// what being activated, hidden, shown or broken does. Facts from base gamex86.dll (idLight's event table 0x101e2ce8,
/// vtable 0x101b5c6c); the address of each is with it.
/// <para>
/// What it lights with is each of its material's stages that's on (<see cref="StagesOn"/>), most often its only one: the stage's
/// colour expressions, worked out with the light's parms and the game time, give the engine light's colour (the game's
/// light colour is that stage colour, times <c>r_lightScale</c> 2). Most light materials are <c>colored</c>, so it's parms 0
/// to 2, which are the light's colour times its level; those whose expressions read the time (flicker tables) are worked
/// out every frame.
/// </para>
/// <para>
/// A light with a model is one entity in the game, so the model's parms 0 to 3 follow the light's colour (SetLightLevel,
/// 0x1004dec0): they're the model entity's <see cref="Doom3ShaderParms"/>.
/// </para>
/// <para>
/// The state is changed on the host and sent to clients by entity number through <see cref="Doom3EntitySync"/>; a fade goes
/// as a fade (from, to, start and end in game time).
/// </para>
/// </summary>
[Title( "Doom 3 Light" ), Category( "Doom 3" ), Icon( "light" )]
public sealed class Doom3Light : Component, IDoom3Animated, IDoom3Saved
{
	const int Count = Expression.ParmCount;

	/// <summary>The light's material as the map was built with it.</summary>
	[Property] public string Shader { get; set; }

	/// <summary>A projected light (one with <c>light_target</c>), whose radius isn't used.</summary>
	[Property] public bool IsProjected { get; set; }

	/// <summary>Where the engine light is from the entity's origin (a point light's center).</summary>
	[Property] public Vector3 Center { get; set; }

	/// <summary>The model its model becomes when it breaks, if any.</summary>
	[Property] public string BrokenModel { get; set; }

	/// <summary>
	/// A fog or blend light, which has no engine light: <see cref="Doom3FogLights"/> draws its box (half sizes
	/// <see cref="Radius"/> about this object, turned with it) from its state each frame.
	/// </summary>
	[Property] public bool IsVolume { get; set; }

	/// <summary>A fog or blend light's box half sizes (its <c>light_radius</c>).</summary>
	[Property] public Vector3 Radius { get; set; }

	bool initialized;
	int levels, currentLevel, count, triggerCount;
	bool breakOnTrigger, broken;
	Vector3 baseColor;
	float[] parms;
	Vector4 fadeFrom, fadeTo;
	int fadeStart, fadeEnd;
	bool fading;

	/// <summary>A material set by a script (setShader) or by breaking, if any.</summary>
	string shaderOverride;

	/// <summary>A radius set by a script (setRadius), if any.</summary>
	Vector3? radiusOverride;

	/// <summary>Whether the host changed it since the map spawned, so that clients that join are sent it.</summary>
	internal bool Changed { get; private set; }

	MaterialDecl material;

	/// <summary>Its material's stages with an image, and those of them that are on: the first, and another or null.</summary>
	MaterialStage[] stages = [];
	MaterialStage stage, second;
	bool readsTime;

	/// <summary>Whether any stage reads a global parm, so it's worked out again whenever one changes.</summary>
	bool readsGlobals;

	/// <summary>
	/// Whether a stage's texture matrix reads the time (or sound), so its image moves every frame: the record is written
	/// again each frame it changes (Mars City 1: the two cloudscroll2 lights and the two fanblade3 fans).
	/// </summary>
	bool movesImage;

	/// <summary>Whether any stage reads <c>sound</c>, the amplitude of what its entity plays.</summary>
	bool readsSound;

	bool soundSourceFound;
	Doom3Light lightParent;

	Doom3Entity Entity => Components.GetInAncestorsOrSelf<Doom3Entity>();

	/// <summary>The light an entity is, if it's one: on its own object, or on one under it that's no entity of its own.</summary>
	public static Doom3Light Of( Doom3Entity entity )
	{
		// Only lights are lights (a light with a model is one entity whose spawn class is idLight too); the rest are
		// answered without looking under them, as every entity event asks.
		if ( !entity.IsValid() || entity.SpawnClass != "idLight" )
			return null;
		if ( entity.Light.IsValid() )
			return entity.Light;
		if ( entity.Components.Get<Doom3Light>( FindMode.EverythingInSelf ) is { } own )
			return entity.Light = own;
		// A light with a model is under the model's object, as a child of its own.
		foreach ( var child in entity.GameObject.Children )
			if ( child.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is null && child.Components.Get<Doom3Light>( FindMode.EverythingInSelf ) is { } light )
				return entity.Light = light;
		return null;
	}

	static Doom3ScriptSystem System( Scene scene ) => Doom3ScriptSystem.Get( scene );

	/// <summary>The game time what happens now starts at (see <see cref="Doom3ScriptSystem.EventTime"/>).</summary>
	int Now => System( Scene )?.EventTime ?? 0;

	/// <summary>
	/// The game time of the last frame run, which what's read now is as of: the game's Think stores a fade's mix each frame,
	/// so an event between frames (a trigger, a GUI) reads the last frame's (checked against a dhewm3 entity trace of
	/// Mars City 1's bioscan_fadein starting as bioscan_fadeout ended).
	/// </summary>
	int Seen => System( Scene )?.GameTime ?? 0;

	/// <summary>
	/// What it spawns with (idLight::Spawn 0x1004f75d, ParseSpawnArgsToRenderLight 0x1004dbe0): parms 0 to 2 from
	/// <c>_color</c> (default "1 1 1"), 3 from <c>shaderParm3</c> (1), 4 from <c>shaderParm4</c> or else minus the game time
	/// in seconds at spawn, 5 to 7 from theirs (0); its base colour is parms 0 to 2; <c>levels</c> (1) is how many steps activating
	/// it dims it by, and it starts at the top one; <c>count</c> (1) how many activations it takes; <c>break</c> (0) breaks it
	/// on the next; <c>start_off</c> turns it off (0x1004f854).
	/// </summary>
	void Initialize()
	{
		if ( initialized )
			return;
		initialized = true;
		InitializeFromKeys();
	}

	/// <summary>
	/// <see cref="Initialize"/>'s work, once. A method of its own: its local functions capture the entity and one is passed
	/// on as a delegate, so the closure is made when the method is entered; in Initialize itself it would be made on every
	/// call, before the check (every Draw of every animated light, and every light event a script calls: ~0.75 MiB per 2 s
	/// idle).
	/// </summary>
	void InitializeFromKeys()
	{
		var entity = Entity;
		string Key( string key ) => entity is null ? null : Doom3EntityEvents.Value( entity, key );
		int Whole( string key, int fallback ) => Key( key ) is { } text ? (int)Doom3EntityEvents.LeadingNumber( text, true ) : fallback;

		parms = SpawnParms( Key );
		baseColor = new Vector3( parms[0], parms[1], parms[2] );
		levels = Whole( "levels", 1 );
		if ( levels <= 0 )
			Log.Warning( $"Invalid light level set on entity #{entity?.Number}({entity?.EntityName})" );
		currentLevel = levels;
		count = Whole( "count", 1 );
		breakOnTrigger = Whole( "break", 0 ) != 0;
		LoadMaterial();
		if ( Whole( "start_off", 0 ) != 0 )
		{
			currentLevel = 0;
			SetLightLevel( publish: false );
		}
	}

	/// <summary>
	/// A light's parms as it spawns, from its keys (ParseSpawnArgsToRenderLight, 0x1004dbe0): 0 to 2 <c>_color</c> (default
	/// "1 1 1"), 3 <c>shaderParm3</c> (1), 4 to 7 theirs (0; a map's lights spawn at game time 0, so parm 4's default of
	/// minus the spawn time is 0: dhewm3 entity trace of Mars City 1, every light without the key had 0 at tic 0).
	/// </summary>
	internal static float[] SpawnParms( Func<string, string> key )
	{
		var result = new float[Count];
		var color = key( "_color" ) is { } text ? Doom3EntityEvents.Vector( text ) : Vector3.One;
		(result[0], result[1], result[2]) = (color.x, color.y, color.z);
		result[3] = key( "shaderParm3" ) is { } three ? Doom3EntityEvents.LeadingNumber( three, false ) : 1;
		for ( int i = 4; i <= 7; i++ )
			result[i] = key( $"shaderParm{i}" ) is { } value ? Doom3EntityEvents.LeadingNumber( value, false ) : 0;
		return result;
	}

	void LoadMaterial()
	{
		var mount = Entity?.Game;
		material = mount?.Decls.FindDeclaredMaterial( shaderOverride ?? Shader ?? "" );
		stages = LightStages( material, keepSound: true );
		(stage, second) = StagesOn( stages, Seen * 0.001f, ParmsAt( Seen ), System( Scene )?.GlobalParms );
		// A stage that reads sound follows its emitter's amplitude (see Doom3SoundEmitter.Amplitude), every frame.
		readsSound = stages.Any( x => x.Color.Take( 3 ).Any( y => y.HasSound ) || x.Condition.HasSound );
		readsTime = stages.Any( ReadsTime ) || readsSound;
		movesImage = stages.Any( x => !x.Matrix.IsIdentity && x.Matrix.Rows.Any( y => y.HasTime || y.HasSound ) );
		readsGlobals = stages.Any( x => x.Color.Take( 3 ).Any( y => y.HasGlobals ) || x.Condition.HasGlobals || x.Matrix.Rows.Any( y => y.HasGlobals ) );
		if ( started )
			System( Scene )?.WatchGlobals( this, readsGlobals );
	}

	/// <summary>
	/// The emitter whose amplitude its <c>sound</c> reads. Doom3.exe's register evaluation (sound operation at 0x485c92) asks
	/// the render light's reference sound for its amplitude, 0 when it has none; idLight sets that (0x1004e953) to its light
	/// parent's emitter if it has a light parent, else its own. A light gets a light parent in idLight's PostSpawn
	/// (0x1004ee20): every light whose emitter exists then (an <c>s_shader</c> that started at spawn, <c>start_off</c> or not;
	/// not one that waits for a trigger) becomes the light parent of the lights it targets, the last such in spawn order
	/// winning. An emitter that plays nothing gives 0 (see <see cref="Doom3SoundEmitter.Amplitude"/>).
	/// </summary>
	Doom3SoundEmitter SoundSource()
	{
		// The search is a method of its own: its lambda captures the name, and a captured local declared here (a pattern
		// variable in an if is the method's) makes the closure on every call, found or not (every frame for a sound-driven light).
		if ( !soundSourceFound )
		{
			soundSourceFound = true;
			FindLightParent();
		}
		if ( lightParent.IsValid() && lightParent.Entity is { } p )
			return p.Components.Get<Doom3SoundEmitter>();
		return Entity?.Components.Get<Doom3SoundEmitter>();
	}

	void FindLightParent()
	{
		if ( Entity is not { EntityName: { Length: > 0 } name } || Scene is null )
			return;
		foreach ( var other in Scene.GetAllComponents<Doom3Light>() )
		{
			if ( other == this || other.Entity is not { } parent )
				continue;
			if ( !parent.Targets.Any( x => string.Equals( x, name, StringComparison.OrdinalIgnoreCase ) ) )
				continue;
			if ( Doom3EntityEvents.Value( parent, "s_shader" ) is not { Length: > 0 } || Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( parent, "s_waitfortrigger" ), true ) != 0 )
				continue;
			if ( lightParent?.Entity is not { } current || parent.Number > current.Number )
				lightParent = other;
		}
	}

	/// <summary>A global parm changed (sys.setShaderParm): its colour is worked out again.</summary>
	internal void GlobalsChanged() => Show();

	/// <summary>Whether a light's stage colour or condition reads the time (flicker tables), so it's worked out every frame.</summary>
	static bool ReadsTime( MaterialStage stage ) => stage is not null && (stage.Color.Take( 3 ).Any( x => x.HasTime ) || stage.Condition.HasTime);

	/// <summary>
	/// Where its colour comes from: "no stage" (parms 0 to 2), "colored" (its stage's colour is parms 0 to 2), "condition
	/// off", "time" (it reads the time), "global" (a global parm), "constant" (no parm), or "scaled" (the parms otherwise).
	/// For <c>doom3_lights</c>.
	/// </summary>
	internal string ColorSource
	{
		get
		{
			Initialize();
			if ( stage is null )
				return "no stage";
			if ( stage.Condition.Evaluate( 0, parms ) == 0 && !stage.Condition.HasTime && !stage.Condition.HasGlobals )
				return "condition off";
			if ( ReadsTime( stage ) )
				return "time";
			if ( readsGlobals )
				return "global";
			if ( Enumerable.Range( 0, 3 ).All( i => stage.Color[i] is Expression.Parm parm && parm.Index == i ) )
				return "colored";
			return stage.Color.Take( 3 ).Any( x => x.HasParms ) ? "scaled" : "constant";
		}
	}

	/// <summary>
	/// Lists the scene's map lights by where their colour comes from (see <see cref="ColorSource"/>), with how many differ
	/// from plain <c>_color</c> (Linear of it), leaving out those that are off.
	/// </summary>
	[ConCmd( "doom3_lights", Help = "Count the Doom 3 map lights by where their colour comes from" )]
	static void PrintLights()
	{
		if ( Sandbox.Game.ActiveScene is not { } scene )
			return;
		var groups = new Dictionary<string, (int All, int Differ)>();
		foreach ( var light in scene.Components.GetAll<Doom3Light>( FindMode.EverythingInDescendants ) )
		{
			var source = light.ColorSource;
			groups.TryGetValue( source, out var group );
			group.All++;
			if ( light.Entity is { } entity && light.Level > 0 && light.Components.Get<Light>( FindMode.EverythingInSelf ) is { } engine )
			{
				var color = Doom3EntityEvents.Value( entity, "_color" ) is { } text ? Doom3EntityEvents.Vector( text ) : Vector3.One;
				var old = new Vector3( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
				var now = engine.LightColor;
				if ( MathF.Abs( now.r - old.x ) > 0.01f || MathF.Abs( now.g - old.y ) > 0.01f || MathF.Abs( now.b - old.z ) > 0.01f )
					group.Differ++;
			}
			groups[source] = group;
		}
		foreach ( var (source, group) in groups.OrderBy( x => x.Key ) )
			Log.Info( $"{source,-14} {group.All,6} lights, {group.Differ} lit ones differ from _color" );
	}

	// ---- What it is now

	/// <summary>Its level now: 0 is off, its <c>levels</c> key is fully on.</summary>
	public int Level
	{
		get
		{
			Initialize();
			return currentLevel;
		}
	}

	/// <summary>Its twelve shader parms now (the renderLight's), a fade played to the game time now.</summary>
	public float[] Parms => ParmsAt( Seen );

	/// <summary>The material it lights with now.</summary>
	public string CurrentShader => shaderOverride ?? Shader;

	/// <summary>Whether it's fading now (fadeInLight, fadeOutLight, or a target's fade).</summary>
	internal bool IsFading => fading;

	/// <summary>
	/// Its parms at a game time, a fade played to then: the game's Think (0x1004e9d0) sets its colour to the mix each frame
	/// from the one it starts in (SetColor with alpha, 0x1004e030: base colour and parm 3, then SetLightLevel). A target's
	/// fade puts its start colour on every target in that frame already (dhewm3 trace: Mars City 1's bioscan_fadeout); a
	/// light's own fade starts from its own colour, so nothing shows until the next.
	/// </summary>
	public float[] ParmsAt( int time )
	{
		Initialize();
		Settle( time );
		var result = parms.ToArray();
		if ( fading && time >= fadeStart )
		{
			var color = Doom3ShaderParms.Mix( fadeFrom, fadeTo, fadeStart, fadeEnd, time );
			float level = Intensity;
			(result[0], result[1], result[2], result[3]) = (color.x * level, color.y * level, color.z * level, color.w);
		}
		return result;
	}

	/// <summary>
	/// <see cref="ParmsAt"/> into a buffer kept on the light, for drawing (worked out every frame for a light whose material
	/// reads the time): the caller mustn't keep it.
	/// </summary>
	float[] DrawParmsAt( int time ) => ParmsInto( time, ref drawParms );

	/// <summary>
	/// <see cref="ParmsAt"/> into a second kept buffer, for callers that read a value or two at once (Color, Parm, a fade's
	/// model colour every frame of a fade), so they don't make a copy each time nor write over a draw's.
	/// </summary>
	float[] ReadParmsAt( int time ) => ParmsInto( time, ref readParms );

	float[] ParmsInto( int time, ref float[] buffer )
	{
		Initialize();
		Settle( time );
		if ( buffer is null || buffer.Length != parms.Length )
			buffer = new float[parms.Length];
		parms.CopyTo( buffer, 0 );
		if ( fading && time >= fadeStart )
		{
			var color = Doom3ShaderParms.Mix( fadeFrom, fadeTo, fadeStart, fadeEnd, time );
			float level = Intensity;
			(buffer[0], buffer[1], buffer[2], buffer[3]) = (color.x * level, color.y * level, color.z * level, color.w);
		}
		return buffer;
	}

	float[] drawParms, readParms;

	/// <summary>Its model's colour and alpha while it fades, which follow the light's; null when it isn't fading then.</summary>
	internal Vector4? ModelColorAt( int time )
	{
		if ( !fading || time < fadeStart )
			return null;
		var p = ReadParmsAt( time );
		return new Vector4( p[0], p[1], p[2], p[3] );
	}

	/// <summary>A fade that's over leaves its colour at its end and stops (0x1004ea32).</summary>
	void Settle( int time )
	{
		if ( !fading || time < fadeEnd )
			return;
		fading = false;
		baseColor = new Vector3( fadeTo.x, fadeTo.y, fadeTo.z );
		parms[3] = fadeTo.w;
		SetLightLevel( publish: Doom3EntitySync.IsAuthority, alpha: fadeTo.w );
	}

	/// <summary>
	/// Before it's changed: what a fade has made of its colour so far is kept as its own (the game's Think stores the mix
	/// each frame), so that what changes it, a new fade among them, starts from there.
	/// </summary>
	void Bake( int time )
	{
		Settle( time );
		if ( !fading || time < fadeStart )
			return;
		var color = Doom3ShaderParms.Mix( fadeFrom, fadeTo, fadeStart, fadeEnd, time );
		baseColor = new Vector3( color.x, color.y, color.z );
		parms[3] = color.w;
		var lit = baseColor * Intensity;
		(parms[0], parms[1], parms[2]) = (lit.x, lit.y, lit.z);
	}

	float Intensity => levels == 0 ? 0 : currentLevel / (float)levels;

	/// <summary>
	/// SetLightLevel (0x1004dec0): parms 0 to 2 of both the light and its model are its base colour times its level over
	/// its levels.
	/// </summary>
	void SetLightLevel( bool publish = true, float? alpha = null )
	{
		var color = baseColor * Intensity;
		(parms[0], parms[1], parms[2]) = (color.x, color.y, color.z);
		ModelParms( true )?.SetFromLight( color, alpha, publish );
		if ( publish )
			Publish();
		else
			Show();
	}

	/// <summary>The parms of its model, if it has one (an entity of its own with renderers).</summary>
	Doom3ShaderParms ModelParms( bool make )
	{
		var entity = Entity;
		if ( entity is null || entity.GameObject == GameObject && !Doom3ShaderParms.Renderers( GameObject, GameObject ).Any() )
			return null;
		var model = make ? Doom3ShaderParms.For( entity ) : entity.Components.Get<Doom3ShaderParms>();
		if ( model is not null )
			model.Light = this;
		return model;
	}

	/// <summary>On the host: shows the change here and sends it to clients.</summary>
	void Publish()
	{
		Show();
		if ( !Doom3EntitySync.IsAuthority )
			return;
		Changed = true;
		Doom3EntitySync.Get( Scene )?.LightChanged( this );
	}

	// ---- What changes it, on the host

	/// <summary>On (0x1004e2d0): its top level, and parm 4 becomes minus the game time in seconds.</summary>
	public void On()
	{
		Initialize();
		Bake( Seen );
		currentLevel = levels;
		parms[4] = -Now * 0.001f;
		SetLightLevel();
		// 0x1004e2fb: its s_shader starts again if it was playing when the light went off, or if it doesn't wait for a trigger.
		if ( Doom3EntitySync.IsAuthority && Entity is { } entity && entity.Components.Get<Doom3SoundEmitter>() is { SpawnShader: { } shader } emitter
			&& (emitter.SoundWasPlaying || !emitter.WaitsForTrigger) )
		{
			emitter.StartShader( shader, 0 );
			emitter.SoundWasPlaying = false;
		}
	}

	/// <summary>Off (0x1004e340): level 0.</summary>
	public void Off()
	{
		Initialize();
		Bake( Seen );
		currentLevel = 0;
		SetLightLevel();
		// 0x1004e357: a sound that plays stops, and is remembered for On.
		if ( Doom3EntitySync.IsAuthority && Entity?.Components.Get<Doom3SoundEmitter>() is { IsPlaying: true } emitter )
		{
			emitter.Stop( 0 );
			emitter.SoundWasPlaying = true;
		}
	}

	/// <summary>
	/// Fade (0x1004e390): from its colour and alpha now (GetColor, parms 0 to 3) to another, starting at the game time now
	/// and lasting the seconds given, rounded to whole milliseconds.
	/// </summary>
	public void Fade( Vector4 to, float seconds )
	{
		Initialize();
		int now = Now;
		var p = ReadParmsAt( Seen );
		Fade( new Vector4( p[0], p[1], p[2], p[3] ), to, now, now + (int)MathF.Round( seconds * 1000 ) );
	}

	/// <summary>A fade with its start given, as a target's fade gives it (see <see cref="Doom3ShaderParms.Fade"/>).</summary>
	internal void Fade( Vector4 from, Vector4 to, int start, int end )
	{
		Initialize();
		Bake( Seen );
		(fadeFrom, fadeTo, fadeStart, fadeEnd, fading) = (from, to, start, end, true);
		Publish();
		// Its model follows the fade on every machine (see Doom3ShaderParms.ParmsAt).
		ModelParms( true )?.Apply();
	}

	/// <summary>fadeInLight (0x1004e420): its top level, then a fade to its <c>_color</c> key (default "1 1 1") with alpha 1.</summary>
	public void FadeIn( float seconds )
	{
		Initialize();
		currentLevel = levels;
		var color = Entity is { } entity && Doom3EntityEvents.Value( entity, "_color" ) is { } text ? Doom3EntityEvents.Vector( text ) : Vector3.One;
		Fade( new Vector4( color, 1 ), seconds );
	}

	/// <summary>fadeOutLight (0x1004eec0): a fade to black with alpha 1 (colorBlack, 0x101e903c). Its level stays.</summary>
	public void FadeOut( float seconds ) => Fade( new Vector4( 0, 0, 0, 1 ), seconds );

	/// <summary>SetColor (vtable 0x34, 0x1004e000): its base colour, then SetLightLevel.</summary>
	public void SetColor( Vector3 color )
	{
		Initialize();
		Bake( Seen );
		baseColor = color;
		SetLightLevel();
	}

	/// <summary>SetColor with alpha (vtable 0x2c, 0x1004e030): its base colour, parm 3 of the light and its model, then SetLightLevel.</summary>
	public void SetColor( Vector4 color )
	{
		Initialize();
		Bake( Seen );
		baseColor = new Vector3( color.x, color.y, color.z );
		parms[3] = color.w;
		SetLightLevel( alpha: color.w );
	}

	/// <summary>GetColor with alpha (vtable 0x38, 0x1004dfd0): parms 0 to 3.</summary>
	public Vector4 Color
	{
		get
		{
			var p = ReadParmsAt( Seen );
			return new Vector4( p[0], p[1], p[2], p[3] );
		}
	}

	/// <summary>setLightParm (0x1004e0d0): one of the light's parms (not its model's).</summary>
	public void SetParm( int index, float value )
	{
		Initialize();
		if ( index is < 0 or >= Count )
		{
			Log.Warning( $"shader parm index ({index}) out of range" );
			return;
		}
		Bake( Seen );
		parms[index] = value;
		Publish();
	}

	/// <summary>setLightParms (0x1004e140): parms 0 to 3 of the light and of its model. Its base colour stays.</summary>
	public void SetParms( Vector4 values )
	{
		Initialize();
		Bake( Seen );
		(parms[0], parms[1], parms[2], parms[3]) = (values.x, values.y, values.z, values.w);
		ModelParms( true )?.SetColor( values );
		Publish();
	}

	/// <summary>getLightParm (0x1004d210).</summary>
	public float Parm( int index ) => index is >= 0 and < Count ? ReadParmsAt( Seen )[index] : 0;

	/// <summary>setRadius / setRadiusXYZ (0x1004e270 / 0x1004e210): its box's half sizes.</summary>
	public void SetRadius( Vector3 radius )
	{
		Initialize();
		radiusOverride = radius;
		Publish();
		ApplyRecord();
	}

	/// <summary>setShader (0x1004e070): another material to light with.</summary>
	public void SetShader( string name )
	{
		Initialize();
		shaderOverride = name;
		LoadMaterial();
		Publish();
		ApplyRecord();
	}

	/// <summary>
	/// Being activated (0x1004eda0): it counts up to its <c>count</c>; then, if it breaks on trigger it breaks (once), else
	/// an off light comes on, and one that's on goes down a level, off at 0.
	/// </summary>
	public void Activate( GameObject activator )
	{
		if ( !Doom3EntitySync.IsAuthority )
			return;
		Initialize();
		if ( ++triggerCount < count )
			return;
		triggerCount = 0;
		if ( breakOnTrigger )
		{
			breakOnTrigger = false;
			Break( activator );
			return;
		}
		if ( currentLevel == 0 )
			On();
		else if ( --currentLevel == 0 )
			Off();
		else
			SetLightLevel();
	}

	/// <summary>
	/// BecomeBroken (0x1004e490): its model becomes its broken one, if it has one; its targets are activated; parms 4 and 7
	/// of its model and of the light become minus the game time in seconds and 1; and its material becomes its
	/// <c>mtr_broken</c> key's, if that's set. Its damage (<c>def_damage</c>) and sound wait for those to be done.
	/// </summary>
	void Break( GameObject activator )
	{
		var entity = Entity;
		broken = true;
		ShowBroken();
		entity?.ActivateTargets( activator );
		float now = -Now * 0.001f;
		if ( ModelParms( true ) is { } model )
		{
			model.SetParm( 4, now );
			model.SetParm( 7, 1 );
		}
		parms[4] = now;
		parms[7] = 1;
		// 0x1004e713: with an s_shader or a snd_broken, the sound stops and the shader's altSound plays instead (snd_broken only
		// for a light without s_shader), on SND_CHANNEL_ANY, its first file.
		if ( entity is not null && Doom3EntitySync.IsAuthority )
		{
			var emitter = entity.Components.Get<Doom3SoundEmitter>();
			var brokenSound = Doom3EntityEvents.Value( entity, "snd_broken" );
			if ( emitter?.SpawnShader is { } shader )
			{
				emitter.Stop( 0 );
				if ( entity.Game?.FindSoundShader( shader )?.AltSound is { Length: > 0 } alt )
					emitter.StartShader( alt, 0, diversity: 0 );
			}
			else if ( !string.IsNullOrEmpty( brokenSound ) )
			{
				emitter ??= Doom3SoundEmitter.For( entity );
				emitter.Stop( 0 );
				emitter.StartShader( brokenSound, 0, diversity: 0 );
			}
		}
		if ( entity is not null && Doom3EntityEvents.Value( entity, "mtr_broken" ) is { Length: > 0 } brokenShader )
		{
			shaderOverride = brokenShader;
			LoadMaterial();
			ApplyRecord();
		}
		Publish();
	}

	/// <summary>The broken model in place of its model, here (every machine does this from the light's state).</summary>
	void ShowBroken()
	{
		if ( string.IsNullOrEmpty( BrokenModel ) || Entity is not { } entity || entity.Game is not { } mount )
			return;
		var path = GameFiles.Normalize( BrokenModel );
		if ( !mount.Files.Has( path ) )
			return;
		var model = Model.Load( $"mount://{mount.Ident}/{path}.vmdl" );
		if ( model is null || model.IsError )
			return;
		foreach ( var renderer in Doom3ShaderParms.Renderers( entity.GameObject, entity.GameObject ) )
			if ( renderer is not SkinnedModelRenderer && renderer.GameObject == entity.GameObject )
			{
				renderer.Model = model;
				renderer.RenderType = MapBuilder.ShadowsOf( mount, renderer, entity.Key( "noshadows" ), true );
			}
	}

	/// <summary>
	/// Its entity was hidden or shown (idLight's Hide 0x1004eca0: level 0; Show 0x1004ed30: On). On the host, or on any
	/// machine when it <paramref name="starts"/> hidden (the <c>hide</c> key), which every machine does itself.
	/// </summary>
	internal void EntityHidden( bool hidden, bool starts )
	{
		if ( !started )
		{
			// Done when it starts (see started).
			if ( starts )
				startsHidden = hidden;
			return;
		}
		if ( !Doom3EntitySync.IsAuthority && !starts )
			return;
		Initialize();
		if ( hidden )
		{
			Bake( Seen );
			currentLevel = 0;
			SetLightLevel( publish: !starts );
		}
		else
			On();
	}

	/// <summary>
	/// UpdateChangeableSpawnArgs (0x1004d0c0), after a target_setkeyval changed its keys: ParseSpawnArgsToRenderLight reads
	/// parms 0 to 2 from <c>_color</c> and 3 to 7 from <c>shaderParm3</c> to <c>7</c> again. Its base colour stays.
	/// </summary>
	internal void KeysChanged()
	{
		Initialize();
		if ( Entity is not { } entity )
			return;
		var color = Doom3EntityEvents.Value( entity, "_color" ) is { } text ? Doom3EntityEvents.Vector( text ) : Vector3.One;
		(parms[0], parms[1], parms[2]) = (color.x, color.y, color.z);
		for ( int i = 3; i <= 7; i++ )
			if ( Doom3EntityEvents.Value( entity, $"shaderParm{i}" ) is { } value )
				parms[i] = Doom3EntityEvents.LeadingNumber( value, false );
		Publish();
	}

	// ---- The engine light

	/// <summary>
	/// Whether it has started (its first update). The engine builds a map's scene in a scene of its own that never updates,
	/// saves it and throws it away, enabling what's added there; nothing here may act before it starts, or the runtime
	/// materials its model gets would be saved in the map's scene as overrides by a path nothing can load ("Couldn't find
	/// file ...@live1.vmat" on every later load).
	/// </summary>
	bool started;

	/// <summary>It was hidden by its <c>hide</c> key before it started.</summary>
	bool startsHidden;

	/// <summary>
	/// Goes up whenever a light starts, is enabled or disabled, or goes away, so that what looks for some of the lights
	/// (<see cref="Doom3FogLights"/>' volume lights) only has to look again then, not every frame.
	/// </summary>
	internal static int SetChanges { get; private set; }

	protected override void OnDisabled() => SetChanges++;

	protected override void OnStart()
	{
		SetChanges++;
		started = true;
		Initialize();
		System( Scene )?.WatchGlobals( this, readsGlobals );
		if ( startsHidden )
		{
			currentLevel = 0;
			SetLightLevel( publish: false );
		}
		if ( brokenBeforeStart )
			ShowBroken();
		if ( recordBeforeStart )
		{
			LoadMaterial();
			ApplyRecord();
		}
		Show();
		if ( readBeforeStart )
			ModelParms( fading )?.Apply();
		(brokenBeforeStart, recordBeforeStart, readBeforeStart) = (false, false, false);
	}

	/// <summary>The host's state reached it before it started (see <see cref="Read"/>): what's left to do when it starts.</summary>
	bool brokenBeforeStart, recordBeforeStart, readBeforeStart;

	protected override void OnDestroy()
	{
		SetChanges++;
		if ( Scene is not null )
			System( Scene )?.WatchGlobals( this, false );
	}

	protected override void OnEnabled()
	{
		SetChanges++;
		if ( !started )
			return;
		Initialize();
		Show();
	}

	/// <summary>Puts what it is now in the engine light, and keeps it up to date while it fades or its material reads the time.</summary>
	void Show()
	{
		if ( !this.IsValid() || Scene is null || !Active )
			return;
		Draw( System( Scene )?.GameTime ?? 0 );
		if ( fading || readsTime || movesImage )
			System( Scene )?.Animate( this );
	}

	bool IDoom3Animated.Animate( int time )
	{
		if ( !this.IsValid() || !Active )
			return false;
		Draw( time );
		return fading || readsTime || movesImage;
	}

	/// <summary>Profiler scope for bringing a light up to date with its material at a game time (under Doom3Scripts.Animate per frame).</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeDraw = new( "Doom3Light.Draw" );

	void Draw( int time )
	{
		using var profile = ScopeDraw.Start();
		if ( IsVolume )
		{
			DrawVolume( time );
			return;
		}
		if ( Components.Get<Light>( FindMode.EverythingInSelf ) is not { } light )
			return;
		var p = DrawParmsAt( time );
		// The game's time register is the game time in seconds (Doom3.exe 0x485ae0 copies view->floatTime).
		float sound = readsSound ? SoundSource()?.Amplitude( time ) ?? 0 : 1;
		var globals = System( Scene )?.GlobalParms;
		float seconds = time * 0.001f;
		var (first, other) = StagesOn( stages, seconds, p, globals, sound );
		// The map's build took those that were on at time 0, so a second one may still not be in the record (lights/tw_scan_1's
		// comes on after a second).
		if ( first != stage || other != second || other is not null && Components.Get<Doom3LightRecord>( FindMode.EverythingInSelf ) is not { HasSecond: true } )
		{
			// Most that switch between two (lights/squarelight_breakable, by parm 7) only do it for the colour.
			bool isSameImage = other is null && second is null && first.Image == stage.Image && first.Repeat == stage.Repeat && first.Matrix.IsIdentity && stage.Matrix.IsIdentity;
			(stage, second) = (first, other);
			if ( !isSameImage )
				ApplyRecord();
		}
		var color = StageColor( stage, seconds, p, globals, sound );
		var secondColor = second is null ? Vector3.Zero : StageColor( second, seconds, p, globals, sound );
		light.LightColor = new Color( MapBuilder.Linear( color.x ), MapBuilder.Linear( color.y ), MapBuilder.Linear( color.z ) );
		// Its image moved by its stage's texture matrix, with the same time and parms (the map's build gave lights with one a
		// record that follows them).
		// One that's animated is only written while it can light what the camera sees: it's worked out every frame, so it's up to
		// date the frame it comes into view (hell1 has 78 such lights, which would otherwise each be written every frame).
		if ( stage is not null && (second is not null || !stage.Matrix.IsIdentity) && Components.Get<Doom3LightRecord>( FindMode.EverythingInSelf ) is { } record
			&& (!(fading || readsTime || movesImage) || MayBeSeen( light )) )
		{
			var (s, t) = Doom3LightRecord.MatrixOf( stage, seconds, p, globals, sound );
			var (secondS, secondT) = Doom3LightRecord.MatrixOf( second, seconds, p, globals, sound );
			record.SetStages( s, t, secondColor, secondS, secondT );
		}
		// A light that's off (or faded to black) is turned off in the engine too. One whose material reads the time stays on
		// while its own colour isn't black, even when its tables dip to black, so that a flicker doesn't turn the engine
		// light (and its shadows) on and off every few frames.
		color = Vector3.Max( color, secondColor );
		bool lit = color.x > 0 || color.y > 0 || color.z > 0;
		light.Enabled = lit || readsTime && (p[0] > 0 || p[1] > 0 || p[2] > 0);
	}

	/// <summary>
	/// Whether the light's reach (a sphere of its engine radius) is in the main camera's view and reaches a map area the camera
	/// can see through the portals (<see cref="Doom3Areas"/>): false only when it surely isn't.
	/// </summary>
	bool MayBeSeen( Light light )
	{
		if ( Scene?.Camera is not { } camera )
			return true;
		float radius = light switch
		{
			PointLight point => point.Radius,
			SpotLight spot => spot.Radius,
			_ => -1,
		};
		if ( radius <= 0 )
			return true;
		if ( !FrustumOf( camera ).IsInside( light.WorldPosition, radius, partially: true ) )
			return false;
		return Doom3Areas.Get( Scene ) is not { HasMap: true } areas || areas.CanSeeBox( camera, BBox.FromPositionAndSize( light.WorldPosition, radius * 2 ) );
	}

	/// <summary>
	/// The camera's frustum, worked out once a frame for every light (the engine makes it again on each call, through its
	/// projection camera, and every light with a moving image asks every frame).
	/// </summary>
	static Frustum FrustumOf( CameraComponent camera )
	{
		if ( camera != frustumCamera || Time.Now != frustumAt || camera.WorldTransform != frustumPlace )
		{
			frustumCamera = camera;
			frustumAt = Time.Now;
			frustumPlace = camera.WorldTransform;
			frustum = camera.GetFrustum();
		}
		return frustum;
	}

	static CameraComponent frustumCamera;
	static float frustumAt = float.NaN;
	static Transform frustumPlace;
	static Frustum frustum;

	// ---- Fog and blend lights

	/// <summary>
	/// A fog or blend light's stage registers now (red, green, blue, alpha, worked out with its parms, the time and its sound),
	/// and whether its stage's condition is on. Doom3.exe hands the registers to glColor4fv as they are, without the light
	/// scale (RB_FogPass 0x4bdf6b, RB_BlendLight 0x4bdce7), and doesn't drop a fog or blend light whose stages are all black
	/// (R_AddLightSurfaces 0x4c9999): one that's off still draws, black (dhewm3 shot of Mars City 1's hangar fog, start_off).
	/// </summary>
	Vector4 volumeColor;
	bool volumeConditionOn = true;

	void DrawVolume( int time )
	{
		var p = DrawParmsAt( time );
		if ( stage is null )
		{
			volumeColor = new Vector4( p[0], p[1], p[2], p[3] );
			volumeConditionOn = true;
			return;
		}
		float seconds = time * 0.001f;
		var globals = System( Scene )?.GlobalParms;
		float sound = readsSound ? SoundSource()?.Amplitude( time ) ?? 0 : 1;
		volumeColor = new Vector4( stage.Color[0].Evaluate( seconds, p, globals, sound ), stage.Color[1].Evaluate( seconds, p, globals, sound ),
			stage.Color[2].Evaluate( seconds, p, globals, sound ), stage.Color[3].Evaluate( seconds, p, globals, sound ) );
		volumeConditionOn = stage.Condition.Evaluate( seconds, p, globals, sound ) != 0;
	}

	/// <summary>Its entity's number, for the order fog and blend lights are drawn in.</summary>
	internal int EntityNumber => Entity?.Number ?? int.MaxValue;

	MaterialDecl volumeMaterial;
	MaterialStage volumeStage;
	Texture volumeImage, volumeFalloff;

	/// <summary>Its material's stage, image and falloff image as the fog pass needs them (again after setShader).</summary>
	void LoadVolume()
	{
		var mount = Entity?.Game;
		volumeMaterial = material;
		volumeStage = material?.Stages.FirstOrDefault( x => x.Image is not null );
		(volumeImage, volumeFalloff) = mount is null ? (null, null) : MapBuilder.RecordImages( mount, mount.Decls.FindMaterial( shaderOverride ?? Shader ?? "" ), false, null );
	}

	/// <summary>
	/// Its record for <see cref="Doom3FogLights"/> (<see cref="Doom3FogLights.Texels"/> texels): its box's S, T and falloff
	/// planes in the world (0 to 1 inside), its colour clamped to 0..1 (glColor4fv clamps), then for a fog light (0, fog
	/// distance, 0, 0) and the box's top face as a world plane (outward, unit: Doom3.exe's frustum[5], 0x4cadc0), for a blend
	/// light (1, source and destination blend factors, image index) and (falloff image index, 0, 0, 0). A blend light whose
	/// stage's condition is off writes kind 2, which draws nothing (RB_BlendLight skips the stage, 0x4bdcad).
	/// </summary>
	internal void WriteVolume( float[] record, int start )
	{
		Initialize();
		if ( volumeMaterial != material )
			LoadVolume();
		// Worked out for the frame drawn (cheap, and right before the light has started too)
		DrawVolume( System( Scene )?.GameTime ?? 0 );
		var radius = radiusOverride ?? Radius;
		radius = new Vector3( MathF.Max( MathF.Abs( radius.x ), 1 ), MathF.Max( MathF.Abs( radius.y ), 1 ), MathF.Max( MathF.Abs( radius.z ), 1 ) );
		var planes = LightPlanes.Point( radius ).ToWorld( WorldRotation, WorldPosition );
		void Put( int texel, Vector4 v ) => (record[start + texel * 4], record[start + texel * 4 + 1], record[start + texel * 4 + 2], record[start + texel * 4 + 3]) = (v.x, v.y, v.z, v.w);
		Put( 0, planes.S );
		Put( 1, planes.T );
		Put( 2, planes.Falloff );
		var c = volumeColor;
		Put( 3, new Vector4( Math.Clamp( c.x, 0, 1 ), Math.Clamp( c.y, 0, 1 ), Math.Clamp( c.z, 0, 1 ), Math.Clamp( c.w, 0, 1 ) ) );
		var kind = (volumeMaterial ?? material)?.LightKind;
		if ( kind == LightKind.Fog )
		{
			// RB_FogPass 0x4bdfa3: the fog's distance is the stage's alpha when that's over 1, else 500.
			Put( 4, new Vector4( 0, c.w > 1 ? c.w : 500, 0, 0 ) );
			// The top face: where the falloff plane reaches 1, as a plane a point's height above it.
			var f = planes.Falloff;
			float length = new Vector3( f.x, f.y, f.z ).Length;
			Put( 5, length > 0 ? new Vector4( f.x / length, f.y / length, f.z / length, (f.w - 1) / length ) : default );
		}
		else if ( kind == LightKind.Blend && volumeStage is { } s )
		{
			Put( 4, new Vector4( volumeConditionOn ? 1 : 2, (int)s.Source, (int)s.Dest, volumeImage?.Index ?? -1 ) );
			Put( 5, new Vector4( volumeFalloff?.Index ?? -1, 0, 0, 0 ) );
		}
		else
			Put( 4, new Vector4( 2, 0, 0, 0 ) );
	}

	/// <summary>
	/// A light's colour from its stage (its material's first stage with an image): the stage's red, green and blue
	/// expressions worked out with the light's parms, or black when its condition is 0, or parms 0 to 2 for a material
	/// without one. That the game lights with the stage's colour rather than <c>_color</c> was checked by picture (a dhewm3
	/// reference shot of a light whose material has a constant colour); where Doom3.exe reads the
	/// light stage's colour registers wasn't found (EvaluateRegisters is 0x485ae0).
	/// </summary>
	internal static Vector3 StageColor( MaterialStage stage, float seconds, IReadOnlyList<float> p, IReadOnlyList<float> globals = null, float sound = 1 )
	{
		if ( stage is null )
			return new Vector3( p[0], p[1], p[2] );
		if ( stage.Condition.Evaluate( seconds, p, globals, sound ) == 0 )
			return Vector3.Zero;
		return new Vector3( stage.Color[0].Evaluate( seconds, p, globals, sound ), stage.Color[1].Evaluate( seconds, p, globals, sound ), stage.Color[2].Evaluate( seconds, p, globals, sound ) );
	}

	/// <summary>
	/// A light material's first stage with an image, which is the only one of every fx's, projectile's and weapon's. Its colour and condition
	/// are taken with <c>sound</c> at 1 (what the map's build and the editor's view show), unless <paramref name="keepSound"/>:
	/// the game's sound-driven lights (<c>_snd</c> materials, <c>red sound * parm0</c>; 1,476 campaign lights, 54 materials)
	/// follow the amplitude of what their entity plays (<see cref="Doom3SoundEmitter.Amplitude"/>), which a light in play
	/// reads every frame.
	/// </summary>
	internal static MaterialStage LightStage( MaterialDecl material, bool keepSound = false ) => LightStages( material, keepSound ).FirstOrDefault();

	/// <summary>All of a light material's stages with an image, as <see cref="LightStage"/> gives its first.</summary>
	internal static MaterialStage[] LightStages( MaterialDecl material, bool keepSound = false ) => material is null ? [] : material.Stages.Where( x => x.Image is not null ).Select( x => new MaterialStage
	{
		Image = x.Image,
		Color = keepSound ? x.Color.ToArray() : x.Color.Select( y => y.WithSound( 1 ) ).ToArray(),
		Condition = keepSound ? x.Condition : x.Condition.WithSound( 1 ),
		Matrix = x.Matrix,
		Repeat = x.Repeat,
	} ).ToArray();

	/// <summary>
	/// The stages a light lights with now, those whose <c>if</c> isn't 0 (dhewm3's light dump: with parm 7 at 1 the first of
	/// lights/squarelight_breakable's two is off and the second on; both of lights/twopass's are). No light material of the
	/// games has more than two on at once. With none on it's the first, which is black (<see cref="StageColor"/>).
	/// </summary>
	internal static (MaterialStage First, MaterialStage Second) StagesOn( MaterialStage[] stages, float seconds, IReadOnlyList<float> p, IReadOnlyList<float> globals = null, float sound = 1 )
	{
		if ( stages.Length <= 1 )
			return (stages.Length == 0 ? null : stages[0], null);
		MaterialStage first = null;
		foreach ( var x in stages )
		{
			if ( x.Condition.Evaluate( seconds, p, globals, sound ) == 0 )
				continue;
			if ( first is not null )
				return (first, x);
			first = x;
		}
		return (first ?? stages[0], null);
	}

	/// <summary>
	/// Goes up whenever its radius or material changes (setRadius, setShader, breaking, or the host's state with either), so
	/// that <see cref="Doom3LightCull"/> works its shape out again.
	/// </summary>
	internal int ShapeVersion { get; private set; }

	/// <summary>A radius set by a script, if any (see <see cref="SetRadius"/>).</summary>
	internal Vector3? RadiusOverride => radiusOverride;

	/// <summary>The projected and falloff images of the record <see cref="ApplyRecord"/> last wrote.</summary>
	readonly List<Resource> recordImages = [];

	/// <summary>
	/// It's about to be moved, by a script or what it's bound to: it gets a record that follows it. Those that the map binds
	/// have theirs already, and one that nothing moves keeps the map's, which costs nothing. A volume light
	/// (<see cref="IsVolume"/>) is drawn from where it is.
	/// </summary>
	internal void Follow()
	{
		if ( IsVolume || Components.Get<Doom3LightRecord>( FindMode.EverythingInSelf ) is not null )
			return;
		Initialize();
		ApplyRecord();
	}

	/// <summary>A new radius or material, here: the engine light's size and the record the mount's shader lights by.</summary>
	void ApplyRecord()
	{
		ShapeVersion++;
		if ( Entity is not { } entity || entity.Game is not { } mount || Components.Get<Light>( FindMode.EverythingInSelf ) is not { } light )
			return;
		var spawn = new MapEntity( new Dictionary<string, string>( entity.Keys, StringComparer.OrdinalIgnoreCase ) );
		LightPlanes planes;
		if ( IsProjected )
		{
			var target = spawn.Vector( "light_target" ) ?? Vector3.Forward;
			var end = spawn.Vector( "light_end" ) is { } e && !e.IsNearlyZero() ? e : target;
			planes = LightPlanes.Projected( target, spawn.Vector( "light_right" ) ?? Vector3.Right, spawn.Vector( "light_up" ) ?? Vector3.Up, spawn.Vector( "light_start" ) ?? Vector3.Zero, end );
		}
		else
		{
			var size = radiusOverride ?? spawn.Vector( "light_radius" ) ?? new Vector3( 300 );
			size = new Vector3( MathF.Max( MathF.Abs( size.x ), 1 ), MathF.Max( MathF.Abs( size.y ), 1 ), MathF.Max( MathF.Abs( size.z ), 1 ) );
			planes = LightPlanes.Point( size );
			if ( light is PointLight point )
				point.Radius = size.Length + Center.Length;
		}
		// The record holds only the images' bindless indices, and the mount keeps its textures weakly: the light holds the
		// ones it draws with until its material changes again (what the map built is held by the map's list).
		recordImages.Clear();
		var (image, falloff) = MapBuilder.RecordImages( mount, mount.Decls.FindMaterial( shaderOverride ?? Shader ?? "" ), IsProjected, recordImages, stage );
		var secondImage = MapBuilder.LightImage( mount, second?.Image, recordImages );
		var record = Components.Get<Doom3LightRecord>( FindMode.EverythingInSelf );
		bool made = record is null;
		if ( made )
		{
			// Lights that stay put had theirs made with the map; this one is made here and follows the light from now on.
			record = GameObject.AddComponent<Doom3LightRecord>( false );
			var (origin, rotation) = MapBuilder.LightPlacement( spawn );
			record.Turn = WorldRotation.Inverse * rotation;
			record.Origin = WorldTransform.PointToLocal( origin );
			if ( !IsProjected && spawn.Bool( "parallel" ) && spawn.Vector( "light_center" ) is { } center && !center.IsNearlyZero() )
				record.Parallel = center.Normal;
		}
		(record.S, record.T, record.Q, record.Falloff) = (planes.S, planes.T, planes.Q, planes.Falloff);
		record.Image = image?.Index ?? -1;
		record.FalloffImage = falloff?.Index ?? -1;
		record.Ambient = material?.LightKind == LightKind.Ambient;
		record.Repeat = Doom3LightRecord.RepeatOf( stage, material );
		var p = ParmsAt( Seen );
		var globals = System( Scene )?.GlobalParms;
		(record.MatrixS, record.MatrixT) = Doom3LightRecord.MatrixOf( stage, Seen * 0.001f, p, globals );
		var (secondS, secondT) = Doom3LightRecord.MatrixOf( second, Seen * 0.001f, p, globals );
		record.SetSecond( second, material, secondImage, second is null ? Vector3.Zero : StageColor( second, Seen * 0.001f, p, globals ), secondS, secondT );
		if ( made )
			record.Enabled = true;
		else
			record.Rewrite();
	}

	// ---- Sync

	/// <summary>
	/// Its state for clients: level, base colour, parms, whether it fades (and from, to, start, end), whether it's broken,
	/// its material if a script or breaking changed it ("" if not), and its radius if a script changed it.
	/// </summary>
	internal void Write( ref ByteStream stream )
	{
		Initialize();
		stream.Write( currentLevel );
		stream.Write( baseColor.x );
		stream.Write( baseColor.y );
		stream.Write( baseColor.z );
		foreach ( var value in parms )
			stream.Write( value );
		stream.Write( (byte)(fading ? 1 : 0) );
		if ( fading )
		{
			Doom3ShaderParms.Write( ref stream, fadeFrom );
			Doom3ShaderParms.Write( ref stream, fadeTo );
			stream.Write( fadeStart );
			stream.Write( fadeEnd );
		}
		stream.Write( (byte)(broken ? 1 : 0) );
		stream.Write( shaderOverride ?? "" );
		stream.Write( (byte)(radiusOverride is null ? 0 : 1) );
		if ( radiusOverride is { } radius )
		{
			stream.Write( radius.x );
			stream.Write( radius.y );
			stream.Write( radius.z );
		}
	}

	/// <summary>On a client: the host's state (see <see cref="Write(ref ByteStream)"/>).</summary>
	internal void Read( ref ByteStream stream )
	{
		Initialize();
		// The host's state already has its hide key in it.
		startsHidden = false;
		currentLevel = stream.Read<int>();
		baseColor = new Vector3( stream.Read<float>(), stream.Read<float>(), stream.Read<float>() );
		for ( int i = 0; i < Count; i++ )
			parms[i] = stream.Read<float>();
		fading = stream.Read<byte>() != 0;
		if ( fading )
		{
			fadeFrom = Doom3ShaderParms.ReadVector4( ref stream );
			fadeTo = Doom3ShaderParms.ReadVector4( ref stream );
			fadeStart = stream.Read<int>();
			fadeEnd = stream.Read<int>();
		}
		bool wasBroken = broken;
		broken = stream.Read<byte>() != 0;
		var shader = stream.Read<string>();
		var newShader = string.IsNullOrEmpty( shader ) ? null : shader;
		Vector3? radius = stream.Read<byte>() != 0 ? new Vector3( stream.Read<float>(), stream.Read<float>(), stream.Read<float>() ) : null;
		bool recordChanged = newShader != shaderOverride || radius != radiusOverride;
		shaderOverride = newShader;
		radiusOverride = radius;
		ShowState( broken && !wasBroken, recordChanged );
	}

	/// <summary>Shows a state it was given (the host's, or a save's): its broken model, its material and size, its colour.</summary>
	void ShowState( bool newlyBroken, bool recordChanged )
	{
		if ( !started )
		{
			// A late joiner's snapshot can reach a light in the frame it's made, before it starts: the state is kept, and what
			// it does to the engine light, its material and its model is left to OnStart, as for everything else here (see
			// started), the way Doom3ShaderParms holds its Apply.
			brokenBeforeStart |= newlyBroken;
			recordBeforeStart |= recordChanged;
			readBeforeStart = true;
			return;
		}
		if ( newlyBroken )
			ShowBroken();
		if ( recordChanged )
		{
			LoadMaterial();
			ApplyRecord();
		}
		Show();
		ModelParms( fading )?.Apply();
	}

	// ---- Saves

	string IDoom3Saved.StateName => "light";

	/// <summary>
	/// Once something has changed it, all of it. A fade goes on by the game clock. dhewm3 kept the level, parms and fades
	/// over a save, and a light that had broken didn't break again.
	/// </summary>
	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		Initialize();
		triggerCount = state.Value( "count", triggerCount );
		if ( !state.Has( "changed", Changed ) )
			return;
		currentLevel = state.Value( "level", currentLevel );
		baseColor = state.Value( "color", baseColor );
		var saved = state.List( "parms", parms, x => x, x => (float)x );
		if ( saved is not null && saved.Count != Count )
			throw new InvalidOperationException( $"a light has {Count} parms, not {saved.Count}" );
		fading = state.Value( "fading", fading );
		fadeFrom = state.Value( "fadeFrom", fadeFrom );
		fadeTo = state.Value( "fadeTo", fadeTo );
		fadeStart = state.Value( "fadeStart", fadeStart );
		fadeEnd = state.Value( "fadeEnd", fadeEnd );
		bool wasBroken = broken;
		broken = state.Value( "broken", broken );
		breakOnTrigger = state.Value( "breaks", breakOnTrigger );
		shaderOverride = state.Value( "shader", shaderOverride );
		bool sized = state.Value( "sized", radiusOverride is not null );
		var radius = state.Value( "radius", radiusOverride ?? default );
		if ( !state.IsReading )
			return;
		startsHidden = false;
		radiusOverride = sized ? radius : null;
		saved?.CopyTo( parms );
		ShowState( broken && !wasBroken, shaderOverride is not null || sized );
		Publish();
	}

	// ---- Script events

	/// <summary>idLight's events, and the idEntity ones whose virtual functions it has its own of (setColor, getColor).</summary>
	internal bool TryCall( ref ScriptCall c )
	{
		switch ( c.Name )
		{
			case "On":
				On();
				return true;
			case "Off":
				Off();
				return true;
			case "fadeInLight":
				FadeIn( c.Float( 0 ) );
				return true;
			case "fadeOutLight":
				FadeOut( c.Float( 0 ) );
				return true;
			case "setLightParm":
				SetParm( (int)c.Float( 0 ), c.Float( 1 ) );
				return true;
			case "setLightParms":
				SetParms( new Vector4( c.Float( 0 ), c.Float( 1 ), c.Float( 2 ), c.Float( 3 ) ) );
				return true;
			case "getLightParm":
			{
				int index = (int)c.Float( 0 );
				if ( index is < 0 or >= Count )
					Log.Warning( $"shader parm index ({index}) out of range" );
				c.Return( Parm( index ) );
				return true;
			}
			case "setRadius":
				SetRadius( new Vector3( c.Float( 0 ) ) );
				return true;
			case "setRadiusXYZ":
				SetRadius( new Vector3( c.Float( 0 ), c.Float( 1 ), c.Float( 2 ) ) );
				return true;
			case "setShader":
				SetShader( c.String( 0 ) );
				return true;
			// idEntity's handlers call the class's SetColor / GetColor (vtable 0x34 / 0x3c), which idLight has its own of.
			// Three floats, not a vector (its event, gamex86.dll 0x101a1482, is "fff"): read as one vector it's (red, 0, 0), and
			// mc_underground's airlock lights go red on both sides (crossFadeEnt fades them with setColor( c_x, c_y, c_z )).
			case "setColor":
				SetColor( new Vector3( c.Float( 0 ), c.Float( 1 ), c.Float( 2 ) ) );
				return true;
			case "getColor":
			{
				var color = Color;
				c.Return( new Vector3( color.x, color.y, color.z ) );
				return true;
			}
		}
		return false;
	}
}
