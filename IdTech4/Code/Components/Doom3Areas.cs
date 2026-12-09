using IdTech4.Formats;
using Sandbox.Diagnostics;

namespace IdTech4;

/// <summary>
/// Which of a Doom 3 map's areas a camera can see, through the portals between them in the map's <c>.proc</c>
/// (<see cref="Proc.Portals"/>), as the game's renderer floods its view (Doom3.exe 0x4b8c90 on):
/// <list type="bullet">
/// <item>The flood starts in the camera's area with its view's four sides, and goes through each portal of an area that
/// isn't shut to sight (<c>blockingBits &amp; 1</c>, PS_BLOCK_VIEW, 0x4b8cb4) and isn't already on the way it came.</item>
/// <item>A portal more than 0.1 behind the eye (its plane faces into the area being left) is skipped; within 1 of it the
/// view goes through unclipped (0x4b8cd7, 0x4b8cff); otherwise the portal is clipped to the view so far and the view
/// beyond it is the planes through the eye and the clipped portal's edges.</item>
/// <item>Doors shut their portal while they're shut and shown (<see cref="Doom3Door.IsAtShutPosition"/>): each door's is
/// the first portal whose points' box touches the door's box grown by 1 (FindPortal 0x4b8060, from idDoor::Spawn
/// 0x10061a3e); hiding a door opens it (0x1005ee04) and showing a shut one shuts it (0x10061c1a). No script calls
/// openPortal or closePortal. A portal that several doors find is shut only while all of them are.</item>
/// </list>
/// Anything it can't tell is taken as seen: a scene that isn't a Doom 3 map, a map whose compiled files this session
/// didn't keep (<see cref="IdTech4Mount.BrushModelsOf"/>), a camera in something solid or outside every area (noclip), and
/// <c>func_portal</c>s, which are left open (their state is the host's alone).
/// Worked out per camera again only when its place, rotation, field of view or the screen size changed, or a door's portal
/// did (doors are looked at when first asked in a frame, and again once they're placed for drawing).
/// </summary>
public sealed class Doom3Areas : GameObjectSystem<Doom3Areas>
{
	/// <summary>A portal more than this far behind the eye is skipped (Doom3.exe 0x4b8cd7: -0.1).</summary>
	const float Behind = 0.1f;

	/// <summary>Within this of a portal the view goes through it unclipped (0x4b8cff: 1).</summary>
	const float Near = 1;

	/// <summary>The most portals one flood goes through before it gives up and takes everything as seen.</summary>
	const int MaxSteps = 4096;

	/// <summary>The most planes the view can have after a portal: the portal's edges (clipping adds one per plane) and the portal itself.</summary>
	const int MaxPlanes = 64;

	static readonly ProfileScope ScopeFlood = new( "Doom3Areas.Flood" );

	public Doom3Areas( Scene scene ) : base( scene )
	{
		// Doors are looked at again once every machine has put them where they're drawn this frame. A client's doors are at
		// their physics place (Doom3EntitySync.PlaceForPhysics, fixed updates run first) until Interpolate (StartUpdate 20)
		// puts them at the drawn place, and Doom3Scripts' update (10) can ask before that through a moving-image light in
		// view (Doom3Light.MayBeSeen). Seen without this (MP1, sampled at frame end): for a frame or two per opening and
		// shutting, a client's portal disagreed with its drawn door both ways (shut door, GUI behind it drawn; open door,
		// portal shut). The host places its movers for drawing before then.
		Listen( Stage.StartUpdate, 21, LookAtDoors, "Doom3Areas.Doors" );
	}

	void LookAtDoors()
	{
		if ( mapWorld.IsValid() && map is not null )
			UpdateDoors( map );
	}

	/// <summary>What the map's areas are, once found; null when there's nothing to go by.</summary>
	sealed class Map
	{
		public Doom3Entity World;
		public Proc Proc;
		public Transform Frame;

		/// <summary>Each portal's points in the scene, its plane (its normal into its negative area) and whether it's shut.</summary>
		public Vector3[][] Points;
		public Plane[] Planes;
		public bool[] Shut;

		/// <summary>Each area's portals.</summary>
		public int[][] AreaPortals;

		/// <summary>The doors that shut each portal, if any.</summary>
		public List<(Doom3Door Door, Doom3Entity Entity)>[] Doors;
		public int Version;
	}

	Map map;
	Doom3Entity mapWorld;

	/// <summary>A camera's areas as last worked out.</summary>
	sealed class View
	{
		public Vector3 Eye;
		public Rotation Rotation;
		public float FieldOfView;
		public Vector2 Size;
		public int Version = -1;
		public bool All;
		public bool[] Seen;
	}

	readonly Dictionary<CameraComponent, View> views = [];
	float frameTime = float.NaN;

	/// <summary>Whether there's a map to go by; until there is, everything is seen and nothing should be kept from <see cref="AreasOf"/>.</summary>
	public bool HasMap => MapNow() is not null;

	/// <summary>
	/// Whether any of some areas (from <see cref="AreasOf"/>) may be seen from a camera. True when it can't be told, or when
	/// <paramref name="areas"/> is null.
	/// </summary>
	public bool CanSee( CameraComponent camera, int[] areas )
	{
		if ( areas is null || camera is null || MapNow() is not { } current )
			return true;
		var view = Look( current, camera );
		if ( view.All )
			return true;
		foreach ( var area in areas )
			if ( (uint)area >= (uint)view.Seen.Length || view.Seen[area] )
				return true;
		return false;
	}

	/// <summary>
	/// Whether any area a box in the scene reaches into may be seen from a camera: the area tree is walked with the box (both
	/// sides of a node it straddles) until a seen area is found. True when it can't be told or the box reaches no area.
	/// </summary>
	public bool CanSeeBox( CameraComponent camera, BBox box )
	{
		if ( camera is null || MapNow() is not { } current )
			return true;
		var view = Look( current, camera );
		if ( view.All )
			return true;
		var nodes = current.Proc.Nodes;
		if ( nodes.Count == 0 )
			return true;
		if ( current.Frame != Transform.Zero )
		{
			var local = BBox.FromPositionAndSize( current.Frame.PointToLocal( box.Center ) );
			foreach ( var corner in box.Corners )
				local = local.AddPoint( current.Frame.PointToLocal( corner ) );
			box = local;
		}
		var center = box.Center;
		var extents = box.Size * 0.5f;
		int top = 0;
		bool reached = false;
		nodeStack[top++] = 0;
		while ( top > 0 )
		{
			int node = nodeStack[--top];
			var (plane, positive, negative) = nodes[node];
			float distance = plane.x * center.x + plane.y * center.y + plane.z * center.z + plane.w;
			float reach = MathF.Abs( plane.x ) * extents.x + MathF.Abs( plane.y ) * extents.y + MathF.Abs( plane.z ) * extents.z;
			for ( int side = 0; side < 2; side++ )
			{
				int child = side == 0 ? positive : negative;
				if ( side == 0 ? distance + reach <= 0 : distance - reach > 0 )
					continue;
				if ( child < 0 )
				{
					int area = -1 - child;
					reached = true;
					if ( (uint)area >= (uint)view.Seen.Length || view.Seen[area] )
						return true;
				}
				else if ( child > 0 && child < nodes.Count )
				{
					// A tree deeper than the stack is taken as seen.
					if ( top >= nodeStack.Length )
						return true;
					nodeStack[top++] = child;
				}
			}
		}
		return !reached;
	}

	readonly int[] nodeStack = new int[1024];

	/// <summary>
	/// The areas of some points in the scene, or null if any is in something solid or outside every area, or there's no map
	/// to go by (so the thing is always taken as seen).
	/// </summary>
	public int[] AreasOf( ReadOnlySpan<Vector3> points )
	{
		if ( MapNow() is not { } current )
			return null;
		Span<int> found = stackalloc int[points.Length];
		int count = 0;
		foreach ( var point in points )
		{
			if ( current.Proc.AreaAt( current.Frame.PointToLocal( point ) ) is not { } area || area < 0 )
				return null;
			if ( !found[..count].Contains( area ) )
				found[count++] = area;
		}
		return found[..count].ToArray();
	}

	/// <summary>The map, found again when the world entity changes, and with the scene's places of its portals kept up to date.</summary>
	Map MapNow()
	{
		if ( mapWorld.IsValid() )
		{
			if ( map is not null && map.Frame != mapWorld.GameObject.WorldTransform )
				Place( map );
			return map;
		}
		// Looked for at most once a second while there's no map (a scene that isn't one, or a map still loading).
		if ( sinceLook < 1 )
			return null;
		sinceLook = 0;
		mapWorld = Scene.GetAllComponents<Doom3Entity>().FirstOrDefault( x => x.IsWorld && !string.IsNullOrEmpty( x.MapName ) );
		map = mapWorld is not null ? Build( mapWorld ) : null;
		views.Clear();
		return map;
	}

	RealTimeSince sinceLook = 10;

	Map Build( Doom3Entity world )
	{
		var mount = Sandbox.Mounting.Directory.Get( world.Mount ) as IdTech4Mount;
		if ( mount?.BrushModelsOf( world.MapName ) is not { Proc: { Nodes.Count: > 0, Portals.Count: > 0 } proc } )
			return null;
		int areas = proc.AreaCount;
		var built = new Map
		{
			World = world,
			Proc = proc,
			Points = new Vector3[proc.Portals.Count][],
			Planes = new Plane[proc.Portals.Count],
			Shut = new bool[proc.Portals.Count],
			Doors = new List<(Doom3Door, Doom3Entity)>[proc.Portals.Count],
		};
		var lists = new List<int>[areas];
		for ( int i = 0; i < proc.Portals.Count; i++ )
		{
			var portal = proc.Portals[i];
			if ( portal.Points.Length < 3 )
				continue;
			foreach ( var area in new[] { portal.Positive, portal.Negative } )
				if ( (uint)area < (uint)areas )
					(lists[area] ??= []).Add( i );
		}
		built.AreaPortals = lists.Select( x => x?.ToArray() ?? [] ).ToArray();

		// Doors' portals, from their boxes in the map where they're placed (see Doom3Door.Bounds).
		foreach ( var door in Scene.GetAllComponents<Doom3Door>() )
		{
			var box = door.Bounds.Grow( 1 );
			for ( int i = 0; i < proc.Portals.Count; i++ )
			{
				var points = proc.Portals[i].Points;
				if ( points.Length == 0 )
					continue;
				var bounds = BBox.FromPoints( points );
				if ( bounds.Mins.x > box.Maxs.x || bounds.Mins.y > box.Maxs.y || bounds.Mins.z > box.Maxs.z
					|| bounds.Maxs.x < box.Mins.x || bounds.Maxs.y < box.Mins.y || bounds.Maxs.z < box.Mins.z )
					continue;
				(built.Doors[i] ??= []).Add( (door, door.Components.Get<Doom3Entity>()) );
				break;
			}
		}
		Place( built );
		return built;
	}

	/// <summary>The portals' points and planes in the scene, from the map's own through its world entity.</summary>
	void Place( Map built )
	{
		built.Frame = built.World.GameObject.WorldTransform;
		for ( int i = 0; i < built.Proc.Portals.Count; i++ )
		{
			var points = built.Proc.Portals[i].Points;
			if ( points.Length < 3 )
				continue;
			var placed = built.Points[i] ??= new Vector3[points.Length];
			for ( int p = 0; p < points.Length; p++ )
				placed[p] = built.Frame.PointToWorld( points[p] );
			// Newell's normal of the points, which points into the negative area (see Proc.Portal).
			var normal = Vector3.Zero;
			var middle = Vector3.Zero;
			for ( int p = 0; p < placed.Length; p++ )
			{
				var a = placed[p];
				var b = placed[(p + 1) % placed.Length];
				normal += new Vector3( (a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y) );
				middle += a;
			}
			normal = normal.Normal;
			built.Planes[i] = new Plane( middle / placed.Length, normal );
		}
		built.Version++;
	}

	/// <summary>Which portals doors shut now. Gives whether any changed.</summary>
	static bool UpdateDoors( Map current )
	{
		bool changed = false;
		for ( int i = 0; i < current.Doors.Length; i++ )
		{
			if ( current.Doors[i] is not { } doors )
				continue;
			bool shut = true;
			foreach ( var (door, entity) in doors )
			{
				if ( !door.IsValid() || entity is { IsHidden: true } || !door.IsAtShutPosition )
				{
					shut = false;
					break;
				}
			}
			if ( shut != current.Shut[i] )
			{
				current.Shut[i] = shut;
				changed = true;
			}
		}
		if ( changed )
			current.Version++;
		return changed;
	}

	View Look( Map current, CameraComponent camera )
	{
		// Doors are looked at once a frame, whichever camera asks first (and again after a client has placed them, see LookAtDoors).
		if ( frameTime != Time.Now )
		{
			frameTime = Time.Now;
			UpdateDoors( current );
		}
		if ( !views.TryGetValue( camera, out var view ) )
		{
			if ( views.Count > 16 )
				views.Clear();
			views[camera] = view = new View { Seen = new bool[current.Proc.AreaCount] };
		}
		var eye = camera.WorldPosition;
		var rotation = camera.WorldRotation;
		var size = Screen.Size;
		if ( view.Version == current.Version && view.Eye == eye && view.Rotation == rotation && view.FieldOfView == camera.FieldOfView && view.Size == size )
			return view;
		view.Version = current.Version;
		view.Eye = eye;
		view.Rotation = rotation;
		view.FieldOfView = camera.FieldOfView;
		view.Size = size;
		if ( view.Seen.Length != current.Proc.AreaCount )
			view.Seen = new bool[current.Proc.AreaCount];
		using ( ScopeFlood.Start() )
			Flood( current, camera, view );
		return view;
	}

	// The flood's working space: the view's planes at each depth and the portal being clipped, kept between floods.
	readonly List<Plane[]> planeStack = [];
	readonly List<int> planeCounts = [];
	bool[] onWay = [];
	Vector3[] winding = new Vector3[MaxPlanes], clipped = new Vector3[MaxPlanes];
	int steps;

	void Flood( Map current, CameraComponent camera, View view )
	{
		Array.Clear( view.Seen );
		view.All = false;
		var eyeMap = current.Frame.PointToLocal( view.Eye );
		if ( current.Proc.AreaAt( eyeMap ) is not { } start || start < 0 || start >= view.Seen.Length )
		{
			view.All = true;
			return;
		}
		if ( onWay.Length != view.Seen.Length )
			onWay = new bool[view.Seen.Length];
		var frustum = camera.GetFrustum();
		var first = PlanesAt( 0 );
		first[0] = frustum.LeftPlane;
		first[1] = frustum.RightPlane;
		first[2] = frustum.TopPlane;
		first[3] = frustum.BottomPlane;
		planeCounts[0] = 4;
		steps = 0;
		Through( current, view, start, 0 );
		if ( steps > MaxSteps )
			view.All = true;
	}

	Plane[] PlanesAt( int depth )
	{
		while ( planeStack.Count <= depth )
		{
			planeStack.Add( new Plane[MaxPlanes] );
			planeCounts.Add( 0 );
		}
		return planeStack[depth];
	}

	/// <summary>An area is seen with the view's planes at a depth; on through its portals.</summary>
	void Through( Map current, View view, int area, int depth )
	{
		view.Seen[area] = true;
		if ( ++steps > MaxSteps )
			return;
		onWay[area] = true;
		var eye = view.Eye;
		foreach ( var index in current.AreaPortals[area] )
		{
			if ( current.Shut[index] || current.Points[index] is not { } points )
				continue;
			var portal = current.Proc.Portals[index];
			int other = portal.Positive == area ? portal.Negative : portal.Positive;
			if ( (uint)other >= (uint)view.Seen.Length || onWay[other] )
				continue;
			// The plane's normal points into the negative area, so leaving the negative area it faces the eye.
			var plane = current.Planes[index];
			float distance = plane.GetDistance( eye );
			if ( area == portal.Positive )
				distance = -distance;
			if ( distance < -Behind )
				continue;

			var planes = planeStack[depth];
			int count = planeCounts[depth];
			var next = PlanesAt( depth + 1 );
			if ( distance < Near )
			{
				Array.Copy( planes, next, count );
				planeCounts[depth + 1] = count;
			}
			else
			{
				int left = Clip( points, planes, count );
				if ( left < 3 )
					continue;
				// The planes through the eye and each edge, facing the clipped portal's middle, and the portal's own facing
				// away from the eye (only what's past it is through it).
				var middle = Vector3.Zero;
				for ( int p = 0; p < left; p++ )
					middle += winding[p];
				middle /= left;
				int made = 0;
				for ( int p = 0; p < left && made < MaxPlanes - 1; p++ )
				{
					var a = winding[p] - eye;
					var b = winding[(p + 1) % left] - eye;
					var normal = Vector3.Cross( a, b );
					if ( normal.LengthSquared < 1e-6f )
						continue;
					normal = normal.Normal;
					if ( Vector3.Dot( normal, middle - eye ) < 0 )
						normal = -normal;
					next[made++] = new Plane( eye, normal );
				}
				var beyond = area == portal.Positive ? plane.Normal : -plane.Normal;
				next[made++] = new Plane( beyond, Vector3.Dot( beyond, plane.Normal ) * plane.Distance );
				planeCounts[depth + 1] = made;
			}
			Through( current, view, other, depth + 1 );
			if ( steps > MaxSteps )
				break;
		}
		onWay[area] = false;
	}

	/// <summary>Clips a portal's points to the planes (keeping what's in front of each) into <see cref="winding"/>. Gives how many are left.</summary>
	int Clip( Vector3[] points, Plane[] planes, int planeCount )
	{
		int count = Math.Min( points.Length, MaxPlanes );
		Array.Copy( points, winding, count );
		for ( int k = 0; k < planeCount && count >= 3; k++ )
		{
			var plane = planes[k];
			int kept = 0;
			for ( int p = 0; p < count && kept < MaxPlanes - 1; p++ )
			{
				var a = winding[p];
				var b = winding[(p + 1) % count];
				float da = plane.GetDistance( a ), db = plane.GetDistance( b );
				if ( da >= 0 )
					clipped[kept++] = a;
				if ( da >= 0 != db >= 0 && kept < MaxPlanes )
					clipped[kept++] = a + (b - a) * (da / (da - db));
			}
			(winding, clipped) = (clipped, winding);
			count = kept;
		}
		return count;
	}
}
