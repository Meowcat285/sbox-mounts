using System.Text.RegularExpressions;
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

	/// <summary>Those that scripts name in full, such as a hunter's while it can be hurt. They don't say for which model.</summary>
	readonly HashSet<SkinDecl> byScripts = [];
	readonly Decls decls;

	/// <param name="decls">What the game declares.</param>
	/// <param name="scripts">The text of the game's scripts.</param>
	public ModelSkins( Decls decls, IEnumerable<string> scripts )
	{
		this.decls = decls;

		foreach ( var script in scripts )
			foreach ( Match match in Regex.Matches( script, "\"(skins[/\\\\][^\"\n]+)\"", RegexOptions.IgnoreCase ) )
				if ( decls.Skins.TryGetValue( DeclName.Normalize( match.Groups[1].Value ), out var named ) )
					byScripts.Add( named );

		foreach ( var skin in decls.Skins.Values )
		{
			foreach ( var model in skin.Models )
				Add( model, skin );
		}

		foreach ( var model in decls.Models.Values )
		{
			var (mesh, skin, _, _) = decls.Resolve( model );
			AddByName( mesh, skin );
			foreach ( var worn in decls.CommandsOf( model ).Where( x => x.Command == "skin" && x.Arguments.Count > 0 ) )
				AddByName( mesh, worn.Arguments[0] );
		}

		foreach ( var entity in decls.Entities.Values )
		{
			var model = decls.ValueOf( entity, "model" );
			if ( string.IsNullOrEmpty( model ) )
				continue;
			var path = decls.Models.TryGetValue( model.ToLowerInvariant(), out var declared ) ? decls.Resolve( declared ).Mesh : GameFiles.Normalize( model );
			AddByName( path, decls.ValueOf( entity, "skin" ) );
			// What it wears once it's dead or gibbed, and whatever its script reads from its keys.
			foreach ( var key in decls.KeysOf( entity ).Where( x => x.StartsWith( "skin_", StringComparison.OrdinalIgnoreCase ) ) )
				AddByName( path, decls.ValueOf( entity, key ) );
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
		byModel.GetValueOrDefault( path, [] ).Where( x => materials.Any( y => Map( x, y ) != y ) )
			.Union( byScripts.Where( x => materials.Any( x.Materials.ContainsKey ) ) ).OrderBy( x => x.Name, StringComparer.Ordinal ).ToArray();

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
