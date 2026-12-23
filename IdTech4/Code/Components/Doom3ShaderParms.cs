using IdTech4.Formats;
using IdTech4.Scripting;

namespace IdTech4;

/// <summary>
/// An entity's twelve shader parms (the game's renderEntity.shaderParms), which its materials read: 0 to 3 are its colour
/// and alpha, 4 is by custom a time offset (minus the game time in seconds that an animation starts at), the rest are what
/// its materials make of them. Made for an entity the first time something changes them at run time (a script, a target,
/// a GUI, being activated, the light it is), on every machine, or by the map for a model that isn't batched whose keys
/// give it parms other than the defaults (<c>MapBuilder.BakeParms</c>).
/// <para>
/// The map bakes each entity's parms from its keys into copies of its materials (see <c>Decls.WithParms</c>), which
/// copies with the same parms share. Once its parms change, every material of its own renderers that reads parms gets a
/// <see cref="LiveMaterial"/> of its own, put in place by index; later changes write its numbers again (it's
/// made again if a stage turns on or off).
/// </para>
/// <para>
/// The parms are changed on the host, which sends them to clients through <see cref="Doom3EntitySync"/> by entity number
/// (late joiners included). A colour fade (idTarget_FadeEntity) goes as a fade, from, to, start and end in game time,
/// which every machine plays on its own clock (the host's frame count).
/// </para>
/// </summary>
[Title( "Doom 3 Shader Parms" ), Category( "Doom 3" ), Icon( "palette" )]
public sealed class Doom3ShaderParms : Component, IDoom3Animated, IDoom3Saved
{
	const int Count = Expression.ParmCount;

	/// <summary>Profiler scope for redrawing an entity's parms at a game time (under Doom3Scripts.Animate per frame).</summary>
	static readonly Sandbox.Diagnostics.ProfileScope ScopeAnimate = new( "Doom3ShaderParms.Animate" );

	float[] parms;
	Vector4 fadeFrom, fadeTo;
	int fadeStart, fadeEnd;
	bool fading;
	bool started;

	/// <summary>idStaticEntity's "active", which its activation toggles (gamex86.dll 0x10052fd0).</summary>
	internal bool StaticActive;

	/// <summary>Whether the host changed it since the map spawned, so that clients that join are sent it.</summary>
	internal bool Changed { get; private set; }

	/// <summary>The light this entity is, whose colour its own follows while the light fades (see <see cref="Doom3Light"/>).</summary>
	internal Doom3Light Light { get; set; }

	readonly Dictionary<ModelRenderer, (Model Model, LiveMaterial[] Materials)> live = [];
	float[] applied;
	float appliedOffset;

	/// <summary>Whether a live material of its reads the time.</summary>
	bool readsTime;

	/// <summary>The parms worked out for a frame, kept between frames (it's looked at every frame while it keeps changing).</summary>
	float[] drawValues;

	Doom3Entity Entity => Components.Get<Doom3Entity>();

	/// <summary>An entity's parms, made for it if it has none yet.</summary>
	public static Doom3ShaderParms For( Doom3Entity entity )
	{
		if ( !entity.IsValid() )
			return null;
		return entity.Components.Get<Doom3ShaderParms>() ?? entity.GameObject.AddComponent<Doom3ShaderParms>();
	}

	/// <summary>
	/// The parms an entity spawns with, as ParseSpawnArgsToRenderEntity (gamex86.dll 0x100209c3) reads them: <c>_color</c>
	/// (default "1 1 1") for 0 to 2, <c>shaderParm3</c> (default 1) and <c>shaderParm4</c> to <c>11</c> (default 0), each a
	/// spawnArg (the map's key, else its entityDef's).
	/// </summary>
	internal static float[] SpawnParms( Doom3Entity entity )
	{
		var result = new float[Count];
		var color = Doom3EntityEvents.Value( entity, "_color" ) is { } text ? Doom3EntityEvents.Vector( text ) : Vector3.One;
		(result[0], result[1], result[2]) = (color.x, color.y, color.z);
		for ( int i = 3; i < Count; i++ )
			result[i] = Doom3EntityEvents.Value( entity, $"shaderParm{i}" ) is { } value ? Doom3EntityEvents.LeadingNumber( value, false ) : i == 3 ? 1 : 0;
		// idFuncEmitter::Spawn (0x10053160): start_off sets parm 8, the particles' stop time, to 0.001 s (none are let go).
		// idFuncSplat derives from it (its type info, 0x101a2500, names idFuncEmitter as the superclass) with no spawn of its
		// own (0x100f3a90 returns), so it does the same.
		if ( entity.SpawnClass is "idFuncEmitter" or "idFuncSplat" && Doom3EntityEvents.LeadingNumber( Doom3EntityEvents.Value( entity, "start_off" ), false ) != 0 )
			result[8] = 0.001f;
		// idStaticEntity::Spawn (0x10052d4a..0x10052d87), which func_static, func_emitter and func_splat run first: a model
		// whose name has ".prt" (case-sensitive) gets parm 4 set to a random whole number of seconds, (rand & 0x7fff) % 32767,
		// over any shaderParm4, so that systems of the same decl aren't in step (dhewm3 traced: alphalabs1's func_emitter_15
		// 22169, func_emitter_31 19430). The game draws it from its shared random sequence, which depends on everything
		// spawned before; here it's a fixed function of the entity's number, the same on every machine.
		if ( entity.SpawnClass is "idStaticEntity" or "idFuncEmitter" or "idFuncSplat" && (Doom3EntityEvents.Value( entity, "model" )?.Contains( ".prt", StringComparison.Ordinal ) ?? false) )
		{
			// The game's generator (seed * 69069 + 1, low 15 bits) stepped twice from the number: no per-process hashing
			int seed = entity.Number;
			IdTech4.Formats.ParticleSim.Next( ref seed );
			result[4] = IdTech4.Formats.ParticleSim.Next( ref seed ) % 32767;
		}
		return result;
	}

	float[] Stored => parms ??= SpawnParms( Entity );

	static Doom3ScriptSystem System( Scene scene ) => Doom3ScriptSystem.Get( scene );

	/// <summary>The game time things that happen now go by (see <see cref="Doom3ScriptSystem.EventTime"/>).</summary>
	int Now => System( Scene )?.EventTime ?? 0;

	/// <summary>The game time of the last frame run, which what's read now is as of (see <see cref="Doom3Light"/>).</summary>
	int Seen => System( Scene )?.GameTime ?? 0;

	/// <summary>
	/// Its parms at a game time, with a fade that's under way played to then. A target's fade puts its start colour on in
	/// the frame it starts (dhewm3 entity trace, Mars City 1's bioscan_fadeout).
	/// </summary>
	public float[] ParmsAt( int time )
	{
		var result = new float[Stored.Length];
		ParmsInto( time, result );
		return result;
	}

	/// <summary><see cref="ParmsAt"/> into an array of the parms' length.</summary>
	void ParmsInto( int time, float[] result )
	{
		Settle( time );
		Stored.CopyTo( result.AsSpan() );
		Vector4 color;
		if ( fading && time >= fadeStart )
			color = Mix( fadeFrom, fadeTo, fadeStart, fadeEnd, time );
		else if ( Light.IsValid() && Light.ModelColorAt( time ) is { } fromLight )
			color = fromLight;
		else
			return;
		(result[0], result[1], result[2], result[3]) = (color.x, color.y, color.z, color.w);
	}

	/// <summary>
	/// Where a fade is at a game time, as idVec4::Lerp (gamex86.dll 0x1014a810) gives it for the fraction of the time
	/// gone: the start at or before 0, the end at or after 1, a straight mix between.
	/// </summary>
	internal static Vector4 Mix( Vector4 from, Vector4 to, int start, int end, int time )
	{
		float f = (time - start) / (float)(end - start);
		if ( end <= start || f >= 1 )
			return to;
		if ( f <= 0 )
			return from;
		return from + (to - from) * f;
	}

	/// <summary>Ends a fade that's over: the colour stays at its end (idTarget_FadeEntity::Think, 0x10097c00).</summary>
	void Settle( int time )
	{
		if ( !fading || time < fadeEnd )
			return;
		fading = false;
		var p = Stored;
		(p[0], p[1], p[2], p[3]) = (fadeTo.x, fadeTo.y, fadeTo.z, fadeTo.w);
	}

	/// <summary>
	/// Before it's changed: what a fade has made of its colour so far is kept as its own (the game sets it each frame), so
	/// that a change, a new fade among them, starts from there.
	/// </summary>
	void Bake( int time )
	{
		Settle( time );
		if ( !fading || time < fadeStart )
			return;
		var color = Mix( fadeFrom, fadeTo, fadeStart, fadeEnd, time );
		var p = Stored;
		(p[0], p[1], p[2], p[3]) = (color.x, color.y, color.z, color.w);
	}

	/// <summary>Its parms now.</summary>
	public float[] Parms => ParmsAt( Seen );

	/// <summary>One parm now; 0 for one out of range (the game warns and reads past its array).</summary>
	public float Parm( int index ) => index is >= 0 and < Count ? Parms[index] : 0;

	/// <summary>Its colour and alpha now, parms 0 to 3 (idEntity::GetColor, 0x1001ca30).</summary>
	public Vector4 Color
	{
		get
		{
			var p = Parms;
			return new Vector4( p[0], p[1], p[2], p[3] );
		}
	}

	/// <summary>
	/// Sets one parm (idEntity::SetShaderParm, 0x10024040): out of range, the game only warns. On the host; clients are
	/// sent it.
	/// </summary>
	public void SetParm( int index, float value )
	{
		if ( index is < 0 or >= Count )
		{
			Log.Warning( $"shader parm index ({index}) out of range" );
			return;
		}
		Bake( Seen );
		Stored[index] = value;
		Publish();
	}

	/// <summary>Parms 0 to 3 (setShaderParms, 0x10022bb0; idEntity::SetColor with alpha).</summary>
	public void SetColor( Vector4 color )
	{
		Bake( Seen );
		var p = Stored;
		(p[0], p[1], p[2], p[3]) = (color.x, color.y, color.z, color.w);
		Publish();
	}

	/// <summary>Parms 0 to 2 (idEntity::SetColor, 0x10024080).</summary>
	public void SetColor( Vector3 color )
	{
		Bake( Seen );
		var p = Stored;
		(p[0], p[1], p[2]) = (color.x, color.y, color.z);
		Publish();
	}

	/// <summary>
	/// Fades its colour and alpha from one to another, as idTarget_FadeEntity does to its targets (0x10097b10, Think
	/// 0x10097c00): from the frame it starts in, its colour is set to the mix each frame (the start colour first), and at
	/// the end to where it ends.
	/// </summary>
	public void Fade( Vector4 from, Vector4 to, int start, int end )
	{
		Bake( Seen );
		(fadeFrom, fadeTo, fadeStart, fadeEnd, fading) = (from, to, start, end, true);
		Publish();
	}

	/// <summary>
	/// Sets parms 0 to 2 and maybe 3 from the light this entity is, as the light does (see <see cref="Doom3Light"/>);
	/// sent to clients if <paramref name="publish"/>, else only here (what every machine works out itself).
	/// </summary>
	internal void SetFromLight( Vector3 color, float? alpha, bool publish )
	{
		var p = Stored;
		(p[0], p[1], p[2]) = (color.x, color.y, color.z);
		if ( alpha is { } a )
			p[3] = a;
		if ( publish )
			Publish();
		else
			Apply();
	}

	/// <summary>A monster's shot starts its model's muzzle flash over by parms 4 and 5, which every machine sets itself as it's told of the shot.</summary>
	internal void SetFlash( float start, float random )
	{
		var p = Stored;
		(p[4], p[5]) = (start, random);
		Apply();
	}

	/// <summary>
	/// What being activated does to an idStaticEntity's parms (gamex86.dll 0x10052fd0): 4 becomes minus the game time in
	/// seconds, 5 whether it's now active (it toggles, from not), and 7 becomes 1 if it was 0, else 0.
	/// </summary>
	internal void StaticActivated()
	{
		int now = Now;
		Bake( Seen );
		StaticActive = !StaticActive;
		var p = Stored;
		p[4] = -now * 0.001f;
		p[5] = StaticActive ? 1 : 0;
		p[7] = p[7] == 0 ? 1 : 0;
		Publish();
	}

	/// <summary>On the host: shows the change here and sends it to clients.</summary>
	void Publish()
	{
		Apply();
		if ( !Doom3EntitySync.IsAuthority )
			return;
		Changed = true;
		Doom3EntitySync.Get( Scene )?.ParmsChanged( this );
	}

	// ---- Sync

	/// <summary>Its state for clients: parms, then whether it fades, and if so from, to, start and end.</summary>
	internal void Write( ref ByteStream stream )
	{
		foreach ( var value in Stored )
			stream.Write( value );
		stream.Write( (byte)(fading ? 1 : 0) );
		if ( !fading )
			return;
		Write( ref stream, fadeFrom );
		Write( ref stream, fadeTo );
		stream.Write( fadeStart );
		stream.Write( fadeEnd );
	}

	/// <summary>On a client: the host's state (see <see cref="Write(ref ByteStream)"/>).</summary>
	internal void Read( ref ByteStream stream )
	{
		var p = Stored;
		for ( int i = 0; i < Count; i++ )
			p[i] = stream.Read<float>();
		fading = stream.Read<byte>() != 0;
		if ( fading )
		{
			fadeFrom = ReadVector4( ref stream );
			fadeTo = ReadVector4( ref stream );
			fadeStart = stream.Read<int>();
			fadeEnd = stream.Read<int>();
		}
		Apply();
	}

	internal static void Write( ref ByteStream stream, Vector4 v )
	{
		stream.Write( v.x );
		stream.Write( v.y );
		stream.Write( v.z );
		stream.Write( v.w );
	}

	internal static Vector4 ReadVector4( ref ByteStream stream ) =>
		new( stream.Read<float>(), stream.Read<float>(), stream.Read<float>(), stream.Read<float>() );

	// ---- Saves

	internal const string SavedAs = "parms";
	string IDoom3Saved.StateName => SavedAs;

	/// <summary>Once something has changed them, all of them. A fade goes on by the game clock.</summary>
	void IDoom3Saved.KeepState( Doom3StateFields state )
	{
		if ( !state.Has( "changed", Changed ) )
			return;
		StaticActive = state.Value( "active", StaticActive );
		var saved = state.List( "parms", Stored, x => x, x => (float)x );
		if ( saved is not null && saved.Count != Count )
			throw new InvalidOperationException( $"there are {Count} shader parms, not {saved.Count}" );
		fading = state.Value( "fading", fading );
		fadeFrom = state.Value( "fadeFrom", fadeFrom );
		fadeTo = state.Value( "fadeTo", fadeTo );
		fadeStart = state.Value( "fadeStart", fadeStart );
		fadeEnd = state.Value( "fadeEnd", fadeEnd );
		if ( !state.IsReading )
			return;
		saved?.CopyTo( Stored );
		Publish();
	}

	// ---- Drawing

	/// <summary>Puts its parms as they are now in its materials, and keeps them in step while they fade.</summary>
	internal void Apply()
	{
		// Not before it starts: the scene a map is built in (MapLoader) never updates and is saved, overrides and all, so live
		// materials made there would be saved as overrides (see Doom3Light).
		if ( !this.IsValid() || !started )
			return;
		// Nor on a client's copy of a network prop before it has its keys, which its parms come from (Doom3Entity.OnRefresh).
		if ( Entity?.Game is null )
			return;
		Draw( System( Scene )?.GameTime ?? 0 );
		if ( KeepsChanging )
			System( Scene )?.Animate( this );
	}

	/// <summary>Its renderers were given another skin: their live materials were made for the last one's.</summary>
	internal void SkinChanged()
	{
		if ( live.Count == 0 )
			return;
		ReleaseLive();
		Apply();
	}

	bool IDoom3Animated.Animate( int time )
	{
		if ( !this.IsValid() )
			return false;
		using var profile = ScopeAnimate.Start();
		Draw( time );
		return KeepsChanging;
	}

	/// <summary>
	/// Whether it has to be looked at each frame: while it or its light fades, and for good once it has a live material
	/// that reads the time, whose offset to the scene's clock has to follow the game's (see <see cref="TimeOffset"/>).
	/// </summary>
	bool KeepsChanging => fading || Light.IsValid() && Light.IsFading || readsTime;

	/// <summary>
	/// How far the time its live materials were last drawn with is from the game's now, in seconds (scene time plus the
	/// offset they were bound with, less the game time); about 0 when they're in step. For <c>doom3_shader_parms</c>.
	/// </summary>
	float TimeError => System( Scene ) is { } system ? (float)(Time.Now + appliedOffset - system.GameTimeAt( Time.NowDouble ) * 0.001) : 0;

	/// <summary>Lists the entities with live materials, how many have been made this session, and how far their time is off.</summary>
	[ConCmd( "doom3_shader_parms", Help = "List the Doom 3 entities whose shader parms changed at run time and their live materials" )]
	static void PrintParms()
	{
		if ( Sandbox.Game.ActiveScene is not { } scene )
			return;
		foreach ( var parms in scene.Components.GetAll<Doom3ShaderParms>( FindMode.EverythingInDescendants ) )
		{
			int live = parms.live.Values.Sum( x => x.Materials.Count( y => y is not null ) );
			Log.Info( $"{parms.Entity?.EntityName,-28} live {live}, reads time {parms.readsTime}, time error {parms.TimeError:0.####} s, parms [{string.Join( " ", parms.Parms.Select( x => x.ToString( "0.###" ) ) )}]" );
		}
		Log.Info( $"{LiveMaterial.Made} live materials made this session; globals [{string.Join( " ", Doom3ScriptSystem.Get( scene )?.GlobalParms.Select( x => x.ToString( "0.###" ) ) ?? [] )}]" );
		foreach ( var info in Sandbox.Mounting.Directory.GetAll() )
			if ( Sandbox.Mounting.Directory.Get( info.Ident ) is IdTech4Mount mount )
				Log.Info( $"{info.Ident}: {mount.GlobalMaterialsInfo}" );
	}

	/// <summary>
	/// The scene's time is what the baked materials read; the live ones read the game's, which parm 4's offsets are in, by
	/// adding this to the scene's. It changes whenever the game's clock and the scene's part: a client jumping or steering
	/// its frame count to the host's (as it does when it joins), or a slow frame that the game's clock doesn't catch up
	/// on (it runs at most 5 frames an update). Live materials that read the time are drawn again when it has moved by more
	/// than a fiftieth of a second.
	/// </summary>
	float TimeOffset => System( Scene ) is { } system ? (float)(system.GameTimeAt( Time.NowDouble ) * 0.001 - Time.Now) : 0;

	void Draw( int time )
	{
		var values = drawValues ??= new float[Stored.Length];
		ParmsInto( time, values );
		float offset = TimeOffset;
		// The offset drifts by a little each frame; only a change of parms, a frame's worth of drift, or a renderer's new model
		// (a light's broken model, whose parms on a client or a late joiner arrive before the light's state) is drawn again.
		if ( applied is not null && values.AsSpan().SequenceEqual( applied ) && MathF.Abs( offset - appliedOffset ) < 0.02f && SameModels() )
			return;
		// A copy of its own when drawn: what it's drawn with may keep it
		values = values.ToArray();
		applied = values;
		appliedOffset = offset;
		if ( Entity?.Game is not { } mount )
			return;
		foreach ( var renderer in Renderers( GameObject, GameObject ) )
			Draw( mount, renderer, values, offset );
	}

	/// <summary>
	/// Whether each renderer it drew still has the model it drew into. Setting a renderer's model doesn't clear its
	/// per-index overrides (ModelRenderer's MaterialAccessor keeps them; what the native scene object does with them wasn't
	/// looked at), so a new model has the old one's live materials taken off by index and its own made (see the other Draw).
	/// </summary>
	bool SameModels()
	{
		foreach ( var (renderer, entry) in live )
			if ( renderer.IsValid() && renderer.Model != entry.Model )
				return false;
		return true;
	}

	void Draw( IdTech4Mount mount, ModelRenderer renderer, float[] values, float offset )
	{
		var model = renderer.Model;
		if ( !live.TryGetValue( renderer, out var entry ) || entry.Model != model )
		{
			Release( renderer, entry.Materials );
			// One without a model is kept too, so that a model given it later is seen (SameModels).
			entry = (model, model is null ? [] : new LiveMaterial[model.Materials.Length]);
			live[renderer] = entry;
		}
		if ( model is null )
			return;
		// A skin's materials are the group's, index for index.
		var materials = MaterialsOf( renderer );
		for ( int i = 0; i < materials.Count && i < entry.Materials.Length; i++ )
		{
			if ( DeclOf( mount, materials[i] ) is not { HasParms: true } declared )
				continue;
			readsTime |= declared.ReadsTime;
			var current = entry.Materials[i];
			if ( current is null )
			{
				entry.Materials[i] = current = LiveMaterial.Build( mount, declared, values, offset );
				renderer.Materials.SetOverride( i, current.Material );
			}
			else if ( current.Update( mount, declared, values, offset ) )
				renderer.Materials.SetOverride( i, current.Material );
		}
	}

	/// <summary>The materials a renderer's model is drawn with: those of its material group, if it has one that the model knows.</summary>
	internal static IReadOnlyList<Material> MaterialsOf( ModelRenderer renderer )
	{
		if ( renderer.Model is not { } model )
			return [];
		var group = renderer.MaterialGroup;
		return string.IsNullOrEmpty( group ) || model.GetMaterialGroupIndex( group ) < 0 ? model.Materials.ToArray() : model.GetMaterials( group ).ToArray();
	}

	/// <summary>
	/// The material that a material the mount built was declared as, still reading its parms: its name is the
	/// declaration's, with the parms it was baked with after an '@'.
	/// </summary>
	internal static MaterialDecl DeclOf( IdTech4Mount mount, Material material )
	{
		var name = material?.Name;
		if ( string.IsNullOrEmpty( name ) )
			return null;
		int scheme = name.IndexOf( "://", StringComparison.Ordinal );
		if ( scheme >= 0 )
		{
			int slash = name.IndexOf( '/', scheme + 3 );
			name = slash >= 0 ? name[(slash + 1)..] : name;
		}
		if ( name.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) )
			name = name[..^5];
		int mark = name.IndexOf( '@' );
		if ( mark >= 0 )
			name = name[..mark];
		return mount.Decls.FindDeclaredMaterial( name );
	}

	/// <summary>The model renderers of an entity: its own and those of children that aren't entities of their own.</summary>
	internal static IEnumerable<ModelRenderer> Renderers( GameObject go, GameObject top )
	{
		if ( go != top && go.Components.Get<Doom3Entity>( FindMode.EverythingInSelf ) is not null )
			yield break;
		foreach ( var renderer in go.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelf ) )
			yield return renderer;
		foreach ( var child in go.Children )
			foreach ( var renderer in Renderers( child, top ) )
				yield return renderer;
	}

	protected override void OnStart()
	{
		started = true;
		Apply();
	}

	protected override void OnRefresh() => Apply();

	/// <summary>Takes a renderer's live materials out of use: its overrides are cleared first, then their textures are freed soon.</summary>
	static void Release( ModelRenderer renderer, LiveMaterial[] materials )
	{
		if ( materials is null )
			return;
		for ( int i = 0; i < materials.Length; i++ )
		{
			if ( materials[i] is null )
				continue;
			if ( renderer.IsValid() )
				renderer.Materials.SetOverride( i, null );
			materials[i].Release();
			materials[i] = null;
		}
	}

	protected override void OnDestroy() => ReleaseLive();

	void ReleaseLive()
	{
		foreach ( var (renderer, entry) in live )
			Release( renderer, entry.Materials );
		live.Clear();
	}

	// ---- Script events

	/// <summary>The events of idEntity's that read or change shader parms and colour (base gamex86.dll, idEntity's event table 0x101e2510).</summary>
	internal static bool TryCall( Doom3Entity entity, ref ScriptCall c )
	{
		switch ( c.Name )
		{
			// 0x10024040
			case "setShaderParm":
				For( entity )?.SetParm( (int)c.Float( 0 ), c.Float( 1 ) );
				return true;
			// 0x10022bb0
			case "setShaderParms":
				For( entity )?.SetColor( new Vector4( c.Float( 0 ), c.Float( 1 ), c.Float( 2 ), c.Float( 3 ) ) );
				return true;
			// 0x1001c9e0
			case "getShaderParm":
			{
				var parms = entity.Components.Get<Doom3ShaderParms>();
				int index = (int)c.Float( 0 );
				if ( index is < 0 or >= Count )
					Log.Warning( $"shader parm index ({index}) out of range" );
				c.Return( parms is not null ? parms.Parm( index ) : index is >= 0 and < Count ? SpawnParms( entity )[index] : 0 );
				return true;
			}
			// 0x1001ca20: the class's SetColor (vtable 0x34). Three floats (the event is "fff", 0x101a1482), not a vector.
			case "setColor":
				For( entity )?.SetColor( new Vector3( c.Float( 0 ), c.Float( 1 ), c.Float( 2 ) ) );
				return true;
			// 0x1001ca30: the class's GetColor (vtable 0x3c).
			case "getColor":
			{
				var color = entity.Components.Get<Doom3ShaderParms>()?.Color ?? (Vector4?)null;
				if ( color is not { } value )
				{
					var spawn = SpawnParms( entity );
					value = new Vector4( spawn[0], spawn[1], spawn[2], spawn[3] );
				}
				c.Return( new Vector3( value.x, value.y, value.z ) );
				return true;
			}
		}
		return false;
	}
}

/// <summary>Something whose look changes over game time, which <see cref="Doom3ScriptSystem"/> brings up to date each frame.</summary>
public interface IDoom3Animated
{
	/// <summary>Brings it up to a game time in milliseconds. Gives whether it still changes.</summary>
	bool Animate( int time );
}
