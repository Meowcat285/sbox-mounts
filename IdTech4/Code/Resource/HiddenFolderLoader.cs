namespace IdTech4;

/// <summary>
/// Stands at a top folder of a mount (<c>models</c>, <c>sound</c>...) for the resources under it that the mount has but
/// doesn't list: those of the game it's a mod of (Resurrection of Evil's mount has base's content, which base's mount
/// lists). The engine asks the nearest loader up a path for what nothing is registered at
/// (<c>ResolveChild</c>), so they still load by their <c>mount://</c> paths, and are registered then,
/// marked <see cref="ResourceFlags.DeveloperOnly"/> so that the spawn menu doesn't show them afterwards. Gives nothing itself.
/// </summary>
sealed class HiddenFolderLoader : ResourceLoader<IdTech4Mount>
{
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = default;
		if ( Host?.MakeHidden( $"{RelativePath}/{name}", out type ) is not { } loader )
			return null;
		loader.Flags |= ResourceFlags.DeveloperOnly;
		return loader;
	}
}
