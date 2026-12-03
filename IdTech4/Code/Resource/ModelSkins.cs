using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// Finds the skins that models can have.
/// </summary>
sealed class ModelSkins
{
	/// <summary>What stands for all of a model's materials.</summary>
	const string AnyMaterial = "*";

	readonly Dictionary<string, List<SkinDecl>> byModel = [];
	readonly Decls decls;

	public ModelSkins( Decls decls )
	{
		this.decls = decls;

		foreach ( var skin in decls.Skins.Values )
		{
			foreach ( var model in skin.Models )
				Add( model, skin );
		}

		foreach ( var model in decls.Models.Values )
		{
			var (mesh, skin, _, _) = decls.Resolve( model );
			AddByName( mesh, skin );
		}

		foreach ( var entity in decls.Entities.Values )
		{
			var model = decls.ValueOf( entity, "model" );
			if ( string.IsNullOrEmpty( model ) )
				continue;
			var path = decls.Models.TryGetValue( model.ToLowerInvariant(), out var declared ) ? decls.Resolve( declared ).Mesh : GameFiles.Normalize( model );
			AddByName( path, decls.ValueOf( entity, "skin" ) );
		}

		// Weapons' scripts give their models the skins that they name with "skin_", such as the rocket launcher's for how
		// many rockets are loaded. Those don't say which models they're for. The rocket launcher names its skins without
		// "skins/", but its script puts that in front of them.
		foreach ( var entity in decls.Entities.Values )
		{
			if ( decls.ValueOf( entity, "model_view" ) is not { Length: > 0 } view )
				continue;
			var meshes = new[] { view, decls.ValueOf( entity, "model_world" ) }
				.Where( x => !string.IsNullOrEmpty( x ) && decls.Models.ContainsKey( x.ToLowerInvariant() ) )
				.Select( x => decls.Resolve( decls.Models[x.ToLowerInvariant()] ).Mesh )
				.Where( x => x is not null ).ToArray();
			foreach ( var (key, value) in entity.Values )
			{
				if ( !key.StartsWith( "skin_", StringComparison.OrdinalIgnoreCase ) || string.IsNullOrWhiteSpace( value ) )
					continue;
				var name = DeclName.Normalize( value );
				if ( !decls.Skins.ContainsKey( name ) )
					name = $"skins/{name}";
				foreach ( var mesh in meshes )
					AddByName( mesh, name );
			}
		}
	}

	void AddByName( string path, string skin )
	{
		if ( path is not null && !string.IsNullOrEmpty( skin ) && decls.Skins.TryGetValue( DeclName.Normalize( skin ), out var decl ) )
			Add( path, decl );
	}

	void Add( string path, SkinDecl skin )
	{
		if ( !byModel.TryGetValue( path, out var skins ) )
			byModel[path] = skins = [];
		if ( !skins.Contains( skin ) )
			skins.Add( skin );
	}

	/// <summary>The skins that change any of a model's materials.</summary>
	public IReadOnlyList<SkinDecl> Find( string path, IReadOnlyList<string> materials ) =>
		byModel.TryGetValue( path, out var skins ) ? skins.Where( x => materials.Any( y => Map( x, y ) != y ) ).OrderBy( x => x.Name, StringComparer.Ordinal ).ToArray() : [];

	/// <summary>What a skin has in place of a material, or the material itself.</summary>
	public static string Map( SkinDecl skin, string material ) =>
		skin.Materials.TryGetValue( material, out var other ) || skin.Materials.TryGetValue( AnyMaterial, out other ) ? other : material;
}

/// <summary>
/// How something that can be moved around collides.
/// </summary>
/// <param name="ClipModel">The path of the model that it collides with, or null if it's the one that's seen.</param>
/// <param name="Mass">Its mass, or nothing if it goes by its size.</param>
sealed record ModelProp( string ClipModel, float Mass );

/// <summary>
/// Finds the models of things that can be moved around.
/// </summary>
sealed class ModelProps
{
	static readonly HashSet<string> classes = new( StringComparer.OrdinalIgnoreCase ) { "idMoveable", "idBarrel", "idExplodingBarrel", "idItem", "idMoveableItem", "idMoveablePDAItem", "idItemPowerup", "idPDAItem", "idObjective", "idVideoCDItem" };

	readonly Dictionary<string, ModelProp> props = [];

	public ModelProps( Decls decls )
	{
		foreach ( var entity in decls.Entities.Values )
		{
			if ( decls.ValueOf( entity, "spawnclass" ) is not { } type || !classes.Contains( type ) || decls.ValueOf( entity, "model" ) is not { Length: > 0 } model )
				continue;

			var clip = decls.ValueOf( entity, "clipmodel" );
			float mass = Lexer.TryParse( decls.ValueOf( entity, "mass" ) ?? "", out float value ) ? value : 0;
			props.TryAdd( GameFiles.Normalize( model ), new ModelProp( string.IsNullOrEmpty( clip ) ? null : GameFiles.Normalize( clip ), mass ) );
		}
	}

	/// <summary>How a model collides if it can be moved around, or null if it can't.</summary>
	public ModelProp Find( string path ) => props.GetValueOrDefault( path );
}
