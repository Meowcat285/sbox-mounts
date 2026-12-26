using IdTech4.Formats;

namespace IdTech4;

/// <summary>
/// What the game drops to the floor as a map starts, dropped on the host before anything else happens in the map: maps
/// have much of it standing a little in the air (caverns2: 28 of its 74 moveables, by up to 18 units). Clients are told
/// where things are as of anything else that moved. A load then puts everything where the save has it.
/// </summary>
/// <remarks>
/// <para>From base gamex86.dll (Resurrection of Evil's has the same code), with dhewm3 runs of maps of both games:</para>
/// <list type="bullet">
/// <item>idMoveable, idBarrel and idExplodingBarrel, unless they have <c>nodrop</c> (0x10059c18, and its dropToFloor and
/// testSolid flags 0x10126940), <c>noimpact</c> and <c>notPushable</c> ones too. Bound ones ride their master instead.</item>
/// <item>One that starts in something solid stays there (0x1012b708). The others go straight down (0x1012b747): each frame
/// by up to 128 units, one after the other by their numbers, until one doesn't get any further, which has it lie still from
/// then on, even with most of it over an edge (0x1012b7f5 to 0x1012b88d). So one that stands on another that falls later
/// than it was looked at stays in the air, as in the game.</item>
/// <item>PDAs, and other items with <c>dropToFloor</c>, by the box of what's drawn of them, not turned with them, once and
/// by up to 64 units (0x1004c960), before the moveables' first frame.</item>
/// <item>idMoveableItem isn't dropped: it falls by its physics (0x1004bf70 leaves it awake), see MapBuilder.</item>
/// </list>
/// </remarks>
static class Doom3FloorDrop
{
	/// <summary>How far a moveable goes down in one of the game's frames.</summary>
	const float Step = 128;

	/// <summary>How far an item is dropped.</summary>
	const float ItemReach = 64;

	/// <summary>Less than this is no way down any more. The game's traces stop a quarter of a unit before what they meet.</summary>
	const float Still = 0.05f;

	/// <summary>How deep one can be in a surface without being taken to start in it.</summary>
	const float Margin = 0.25f;

	/// <summary>How many frames one falls at most before it's left where the map has it: there's no floor.</summary>
	const int MaxFrames = 64;

	/// <summary>
	/// What neither stops: what's only there for players, monsters or shots, and those who walk about. The monster clip that
	/// the navmesh is made from can still be met by traces as a map starts.
	/// </summary>
	static readonly string[] fallsPast = ["trigger", "npc", "player", "ragdoll", "debris", MapBuilder.PlayerClipTag, MapBuilder.ActorClipTag, Doom3MapNavigation.ClipTag, ItemPrefabLoader.Tag];

	static readonly Sandbox.Diagnostics.ProfileScope Scope = new( "Doom3FloorDrop.Apply" );

	/// <summary>One that's still falling.</summary>
	sealed class Falling
	{
		public Doom3Entity Entity;
		public Rigidbody Body;
		public Vector3 From;
		public bool IsNew = true;
	}

	/// <summary>On the host, as a map's world starts, with those gone that its skill leaves out.</summary>
	internal static void Apply( Doom3Entity world )
	{
		if ( !Doom3EntitySync.IsAuthority || world.Scene.IsEditor )
			return;
		using var _ = Scope.Start();
		var parent = Doom3EntitySync.MapParentOf( world.GameObject );
		List<Falling> falling = [];
		List<Doom3Entity> items = [];
		foreach ( var entity in world.Scene.GetAllComponents<Doom3Entity>() )
		{
			if ( entity.IsWorld || entity.IsSpawned || entity.IsBound || entity.GameObject.IsDestroyed || Doom3EntitySync.MapParentOf( entity.GameObject ) != parent )
				continue;
			if ( entity.SpawnClass is "idMoveable" or "idBarrel" or "idExplodingBarrel" )
			{
				if ( entity.Components.Get<Rigidbody>() is { } body && !Flag( entity, "nodrop" ) )
					falling.Add( new Falling { Entity = entity, Body = body, From = entity.WorldPosition } );
			}
			else if ( entity.SpawnClass is "idItem" or "idPDAItem" or "idVideoCDItem" or "idItemPowerup" && Flag( entity, "dropToFloor" ) )
				items.Add( entity );
		}
		foreach ( var item in items )
			DropItem( item );
		falling.Sort( ( a, b ) => a.Entity.Number.CompareTo( b.Entity.Number ) );
		for ( int i = 0; i < MaxFrames && falling.Count > 0; i++ )
			falling.RemoveAll( x => !Fall( x ) );
		foreach ( var lost in falling )
			Place( lost.Entity, lost.From );
	}

	static bool Flag( Doom3Entity entity, string key ) => PlayerItems.Atoi( Doom3EntityEvents.Value( entity, key ) ) != 0;

	/// <summary>Has one fall for a frame. Gives whether it goes on falling.</summary>
	static bool Fall( Falling falling )
	{
		var (entity, body) = (falling.Entity, falling.Body);
		// A hidden one falls too, and what it falls with is off meanwhile.
		var off = entity.IsHidden ? entity.Components.GetAll<Collider>( FindMode.DisabledInSelf ).ToArray() : [];
		foreach ( var collider in off )
			collider.Enabled = true;
		try
		{
			var at = entity.WorldPosition;
			var trace = entity.Scene.Trace.Body( body, at + Vector3.Down * Step ).IgnoreGameObjectHierarchy( entity.GameObject ).WithoutTags( fallsPast ).Run();
			if ( falling.IsNew && (trace.StartedSolid || IsInSurface( entity )) )
				return false;
			falling.IsNew = false;
			if ( at.z - trace.EndPosition.z < Still )
				return false;
			Place( entity, trace.EndPosition );
			return true;
		}
		finally
		{
			foreach ( var collider in off )
				collider.Enabled = false;
		}
	}

	/// <summary>
	/// Whether an edge of its body goes through a surface. A surface of triangles is something solid for the game's test of
	/// where one starts, whichever side the body's middle is on, but a sweep that starts across one doesn't say so.
	/// </summary>
	static bool IsInSurface( Doom3Entity entity )
	{
		foreach ( var collider in entity.Components.GetAll<ModelCollider>( FindMode.EnabledInSelf ) )
		{
			if ( collider.Model?.Physics is not { } physics )
				continue;
			var world = collider.WorldTransform;
			foreach ( var hull in physics.Parts.SelectMany( x => x.Hulls ) )
			{
				// A little smaller, so that what lies on a floor isn't in it.
				var center = hull.Bounds.Center;
				var size = hull.Bounds.Size;
				var smaller = new Vector3( Inner( size.x ), Inner( size.y ), Inner( size.z ) );
				foreach ( var edge in hull.GetLines() )
				{
					var a = world.PointToWorld( center + (edge.Start - center) * smaller );
					var b = world.PointToWorld( center + (edge.End - center) * smaller );
					// A triangle is only met from its front.
					if ( Meets( a, b ) || Meets( b, a ) )
						return true;
				}
			}
		}
		return false;

		static float Inner( float size ) => size > Margin * 4 ? 1 - Margin * 2 / size : 0.5f;
		bool Meets( Vector3 from, Vector3 to ) =>
			entity.Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( entity.GameObject ).WithoutTags( fallsPast ).Run().Hit;
	}

	static void DropItem( Doom3Entity item )
	{
		if ( item.Components.Get<ModelRenderer>( FindMode.EverythingInSelf ) is not { Model: { } model } )
			return;
		var at = item.WorldPosition;
		var trace = item.Scene.Trace.Box( model.Bounds, at, at + Vector3.Down * ItemReach ).IgnoreGameObjectHierarchy( item.GameObject ).WithoutTags( fallsPast ).Run();
		if ( !trace.StartedSolid )
			Place( item, trace.EndPosition );
	}

	static void Place( Doom3Entity entity, Vector3 position )
	{
		if ( entity.WorldPosition.AlmostEqual( position, 0.001f ) )
			return;
		bool asleep = entity.Components.Get<Rigidbody>() is { Sleeping: true };
		entity.WorldPosition = position;
		entity.Transform.ClearInterpolation();
		// Being put somewhere wakes a body.
		if ( asleep )
			entity.Components.Get<Rigidbody>().Sleeping = true;
	}
}
