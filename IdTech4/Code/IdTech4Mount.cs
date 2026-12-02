using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Shared implementation for idTech 4 games, whose content lives in pk4 archives.
/// </summary>
public abstract class IdTech4Mount : BaseGameMount
{
	protected abstract long AppId { get; }

	/// <summary>The folders that the game's archives are in. Those of later ones override earlier ones.</summary>
	protected abstract IReadOnlyList<string> Folders { get; }

	/// <summary>Folders of materials that are only for something other than surfaces.</summary>
	protected virtual IReadOnlyList<string> ExcludedMaterials => ["lights/", "fogs/", "guis/", "gfx/", "fonts/", "ui/", "video/", "splash/", "sound/", "_"];

	public override long? SteamAppId => AppId;

	BaseFileSystem fileSystem;
	readonly Dictionary<string, TextureLoader> textures = [];
	readonly Dictionary<string, MaterialLoader> materials = [];
	readonly Dictionary<ImageProgram, WeakReference<Texture>> programs = [];
	readonly Dictionary<string, WeakReference<Texture>> cubes = [];
	readonly Dictionary<string, WeakReference<Material>> builtMaterials = [];
	Texture flatNormal;
	Material invisible;

	internal GameFiles Files { get; private set; }
	internal Decls Decls { get; private set; }

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) )
			return;

		fileSystem = context.GetFileSystem( AppId );
		IsInstalled = fileSystem is not null && Folders.Any( x => Archives( x ).Any() );
	}

	/// <summary>In the order that they're loaded in.</summary>
	IEnumerable<string> Archives( string folder ) => fileSystem.FindFile( folder, "*.pk4" ).Select( x => $"{folder}/{x}" ).Order( StringComparer.OrdinalIgnoreCase );

	protected override Task Mount( MountContext context )
	{
		if ( fileSystem is null )
			return Task.CompletedTask;

		Files = new GameFiles();
		foreach ( var archive in Folders.SelectMany( Archives ) )
			Files.Add( () => fileSystem.OpenRead( archive ) );

		Decls = new Decls( Files );
		foreach ( var error in Decls.Errors )
			Log.Trace( error );

		AddTextures( context );
		AddMaterials( context );
		AddModels( context );
		AddMaps( context );

		IsMounted = true;
		return Task.CompletedTask;
	}

	void AddTextures( MountContext context )
	{
		var names = Files.Paths.Where( x => x.EndsWith( ".tga" ) ).Select( x => x[..^".tga".Length] )
			.Concat( Files.Paths.Where( x => x.StartsWith( "dds/" ) && x.EndsWith( ".dds" ) ).Select( x => x["dds/".Length..^".dds".Length] ) )
			// Those are of what's made out of other images.
			.Where( x => !x.StartsWith( "addnormals/" ) && !x.StartsWith( "heightmap/" ) && !x.StartsWith( "makealpha/" ) && !x.StartsWith( "makeintensity/" ) );
		foreach ( var name in names )
		{
			if ( textures.ContainsKey( name ) )
				continue;
			var loader = new TextureLoader( name );
			textures[name] = loader;
			context.Add( ResourceType.Texture, name, loader );
		}
	}

	void AddMaterials( MountContext context )
	{
		foreach ( var decl in Decls.Materials.Values )
		{
			if ( decl.IsInvisible || decl.IsLight || ExcludedMaterials.Any( x => decl.Name.StartsWith( x ) ) )
				continue;
			if ( decl.IsSky )
			{
				if ( SkyCube( decl ) is not null )
					context.Add( ResourceType.Material, decl.Name, new SkyLoader( decl ) );
				continue;
			}
			AddMaterial( context, decl.Name );
		}
	}

	void AddMaterial( MountContext context, string name )
	{
		if ( materials.ContainsKey( name ) )
			return;
		var loader = new MaterialLoader( name );
		materials[name] = loader;
		context.Add( ResourceType.Material, name, loader );
	}

	void AddModels( MountContext context )
	{
		var skins = new ModelSkins( Decls );
		var props = new ModelProps( Decls );
		foreach ( var path in Files.Paths.Where( x => x.EndsWith( ".lwo" ) || x.EndsWith( ".ase" ) ) )
			context.Add( ResourceType.Model, path, new ModelLoader( path, skins, props.Find( path ) ) { Flags = ResourceFlags.NeverRagdoll } );

		var skeletons = Decls.Models.Values.Select( x => (Decl: x, Decls.Resolve( x ).Mesh) ).Where( x => x.Mesh is not null ).ToLookup( x => x.Mesh, x => x.Decl );
		var actors = ActorModels();
		foreach ( var path in Files.Paths.Where( x => x.EndsWith( ".md5mesh" ) ) )
		{
			var decls = skeletons[path].ToArray();
			context.Add( ResourceType.Model, path, new SkinnedModelLoader( path, skins, decls, decls.Any( x => actors.Contains( x.Name ) ) ) );
		}
	}

	/// <summary>Those of the game's classes that are flesh wherever their materials don't say (in gamex86.dll).</summary>
	static readonly HashSet<string> actorClasses = new( StringComparer.OrdinalIgnoreCase ) { "idActor", "idPlayer", "idAI", "idAI_Vagary" };

	/// <summary>The names of the models of characters, monsters and players.</summary>
	HashSet<string> ActorModels() => Decls.Entities.Values
		.Where( x => actorClasses.Contains( Decls.ValueOf( x, "spawnclass" ) ?? "" ) )
		.Select( x => Decls.ValueOf( x, "model" )?.ToLowerInvariant() )
		.Where( x => x is not null )
		.ToHashSet();

	/// <summary>The game's text in English, by the names that stand in for it.</summary>
	Dictionary<string, string> ReadStrings()
	{
		var strings = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		if ( !Files.Has( "strings/english.lang" ) )
			return strings;
		var scanner = new Scanner( Files.Read( "strings/english.lang" ) );
		scanner.Expect( '{' );
		while ( !scanner.AtEnd && !scanner.TryTake( '}' ) )
			strings.TryAdd( scanner.Next(), scanner.Next() );
		return strings;
	}

	void AddMaps( MountContext context )
	{
		Dictionary<string, string> strings = null;
		foreach ( var path in Files.Paths.Where( x => x.StartsWith( "maps/" ) && x.EndsWith( ".proc" ) ) )
		{
			var name = path["maps/".Length..^".proc".Length];
			if ( !Files.Has( $"maps/{name}.map" ) )
				continue;

			var decl = Decls.Maps.GetValueOrDefault( name );
			var title = decl is null ? null : Decls.ValueOf( decl, "devname" ) ?? Decls.ValueOf( decl, "name" );
			if ( title?.StartsWith( '#' ) == true )
				title = (strings ??= ReadStrings()).GetValueOrDefault( title, title );
			// Those that aren't played: tests, and what holds the model of the PDA.
			var flags = decl is null ? ResourceFlags.DeveloperOnly : default;
			context.Add( ResourceType.Scene, $"maps/{name}", new MapLoader( name, title ) { Flags = flags } );
		}
	}

	/// <summary>The texture of an image, or null if the game doesn't have it.</summary>
	internal Texture FindTexture( ImageProgram image )
	{
		if ( programs.TryGetValue( image, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		if ( image.IsFile && !textures.ContainsKey( image.Name ) )
			return null;

		var texture = CreateTexture( image.IsFile ? $"mount://{Ident}/{image.Name}.vtex" : null, image );
		// Its first image is better than none.
		if ( !image.IsFile )
			texture ??= FindTexture( image.Arguments[0] );
		if ( texture is not null )
			programs[image] = new WeakReference<Texture>( texture );
		return texture;
	}

	internal Texture CreateTexture( string name, ImageProgram image )
	{
		try
		{
			return image.Run( x => TextureBuilder.Read( Files, x ) ) is { } result ? TextureBuilder.Create( name ?? $"{Ident}/{image}", result ) : null;
		}
		catch ( InvalidDataException ex )
		{
			Log.Warning( $"Can't load {image}: {ex.Message}" );
			return null;
		}
	}

	/// <summary>The texture of a cube, or null if the game doesn't have it.</summary>
	/// <param name="path">What the paths of its faces start with.</param>
	/// <param name="isCamera">Whether they're named by where a camera points.</param>
	internal Texture FindCube( string path, bool isCamera )
	{
		if ( cubes.TryGetValue( path, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		var texture = TextureBuilder.CreateCube( $"{Ident}/{path}", x => TextureBuilder.Read( Files, x ), path, isCamera );
		if ( texture is not null )
			cubes[path] = new WeakReference<Texture>( texture );
		return texture;
	}

	/// <summary>The material by a name that a model gives it, or null if nothing's seen of it.</summary>
	internal Material FindMaterial( string name )
	{
		if ( Decls.FindMaterial( name ) is not { IsInvisible: false, IsSky: false } decl || decl.Deform == DeformKind.Particle )
			return null;
		return BuildMaterial( decl );
	}

	/// <summary>Where what's made of a material is drawn among the rest, lowest first, as the game sorts them.</summary>
	internal float SortOf( string name ) =>
		Decls.FindMaterial( name ) is { } decl && FindMaterial( name ) is { } material ? decl.SortOrder( material.GetFeature( "F_BLEND" ) != 0 ) : 0;

	/// <summary>
	/// Whether what's made of a material is drawn after everything else, which is when the game copies the screen for
	/// what draws with it. Only what's drawn over what's behind it can be: the engine draws the rest first anyway.
	/// </summary>
	internal bool IsPostProcess( string name ) =>
		FindMaterial( name ) is { } material && material.GetFeature( "F_BLEND" ) != 0 && SortOf( name ) >= MaterialDecl.PostProcessSort;

	/// <summary>
	/// Whether a map draws surfaces of a material after everything else, apart from the model that they're in. Sprites
	/// and tubes (heat haze is often a sprite) keep their deforms wherever they're moved to, since their vertices hold
	/// the way to their middles; other deforms are left where they were, by where they are in their own model.
	/// </summary>
	internal bool IsDrawnLast( string name ) =>
		Decls.FindMaterial( name ) is { Deform: DeformKind.None or DeformKind.Sprite or DeformKind.Tube } && IsPostProcess( name );

	/// <summary>
	/// The material for a declaration, which is shared by everything that uses it. Loading by path doesn't come back
	/// to the mount for materials, so they're all made here.
	/// </summary>
	internal Material BuildMaterial( MaterialDecl decl )
	{
		if ( builtMaterials.TryGetValue( decl.Name, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		var material = new MaterialBuilder( this, decl ).Build( $"mount://{Ident}/{decl.Name}.vmat" );
		builtMaterials[decl.Name] = new WeakReference<Material>( material );
		return material;
	}

	/// <summary>The cube that a sky is drawn with, or null if it isn't one that the engine can draw.</summary>
	static string SkyCube( MaterialDecl decl ) =>
		decl.Stages.FirstOrDefault( x => x.TexGen is TexGen.Skybox or TexGen.WobbleSky ) is { Cube: { } cube, IsCameraCube: true } ? cube : null;

	/// <summary>The material for a sky, or null if it isn't one that the engine can draw.</summary>
	internal Material BuildSky( MaterialDecl decl )
	{
		if ( builtMaterials.TryGetValue( decl.Name, out var weak ) && weak.TryGetTarget( out var found ) && found.IsValid() )
			return found;
		if ( SkyCube( decl ) is not { } cube || FindCube( cube, true ) is not { } texture )
			return null;

		// By the shader's path: by its name alone it's the error shader until something else has loaded it.
		var material = Material.Create( $"mount://{Ident}/{decl.Name}.vmat", "shaders/sky.shader" );
		material.Set( "g_tSkyTexture", texture );
		material.Set( "SkyTexture", texture );
		Dependencies.Keep( material, [texture] );
		builtMaterials[decl.Name] = new WeakReference<Material>( material );
		return material;
	}

	/// <summary>For skins that hide parts of models.</summary>
	internal Material Invisible => invisible.IsValid() ? invisible : invisible = MaterialBuilder.BuildInvisible( $"{Ident}/invisible" );

	internal Texture FlatNormal => flatNormal.IsValid() ? flatNormal : flatNormal = Texture.Create( 1, 1 ).WithName( $"{Ident}/flat" ).WithData( new byte[] { 128, 128, 255, 255 } ).Finish();

	protected override void Shutdown()
	{
		Files?.Dispose();
		Files = null;
		Decls = null;
		textures.Clear();
		materials.Clear();
		programs.Clear();
		cubes.Clear();
		builtMaterials.Clear();
		flatNormal = null;
		invisible = null;
	}
}
