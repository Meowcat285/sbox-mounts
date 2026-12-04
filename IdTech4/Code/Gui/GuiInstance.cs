using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// A GUI's state: the values the game gives it, which its windows read as <c>gui::name</c>. From gamex86.dll
/// (0x1001d1f0): an entity's keys that start with <c>gui_parm</c> are copied in under their own names, and
/// <c>gui_noninteractive</c> as <c>noninteractive</c>.
/// </summary>
public sealed class GuiState
{
	readonly Dictionary<string, string> values = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Values read as numbers, worked out once for each value (expressions read them every tick).</summary>
	readonly Dictionary<string, float[]> numbers = new( StringComparer.OrdinalIgnoreCase );

	public string Get( string name ) => values.GetValueOrDefault( name ) ?? "";

	public void Set( string name, string value )
	{
		values[name] = value ?? "";
		numbers.Remove( name );
	}

	/// <summary>A part of a value read as numbers split by spaces or commas, or 0.</summary>
	public float Number( string name, int part )
	{
		if ( !numbers.TryGetValue( name, out var parts ) )
			numbers[name] = parts = GuiVariable.ParseNumbers( Get( name ) );
		return part < parts.Length ? parts[part] : 0;
	}

	public IReadOnlyDictionary<string, string> Values => values;

	/// <summary>The state an entity's keys give a GUI.</summary>
	public static GuiState FromEntity( IEnumerable<KeyValuePair<string, string>> keys )
	{
		var state = new GuiState();
		foreach ( var (key, value) in keys )
		{
			if ( key.StartsWith( "gui_parm", StringComparison.OrdinalIgnoreCase ) )
				state.Set( key, value );
			else if ( key.Equals( "gui_noninteractive", StringComparison.OrdinalIgnoreCase ) )
				state.Set( "noninteractive", Lexer.TryParse( value, out float on ) && on != 0 ? "1" : "0" );
		}
		return state;
	}
}

/// <summary>
/// A GUI that's running: its windows, its time and its state. Time is the GUI's own, in milliseconds, which is the
/// game's time where it's shown (so GUIs that are the same file stay in step, as the game shares those that have no
/// <c>gui_parm</c>s). It runs only while it's drawn, as in the game; then whatever was due runs at once.
/// </summary>
public sealed class GuiInstance
{
	public GuiDecl Decl { get; }
	public GuiState State { get; }
	public GuiWindow Desktop { get; }
	public float Time { get; private set; }

	/// <summary>Commands that do nothing here yet (<c>runScript</c>, <c>localSound</c> …), for whoever wants them.</summary>
	public Action<GuiWindow, GuiCommand.Other> OnCommand { get; set; }

	readonly Dictionary<string, GuiWindow> windows = new( StringComparer.OrdinalIgnoreCase );

	public GuiInstance( GuiDecl decl, GuiState state )
	{
		Decl = decl;
		State = state ?? new GuiState();
		Desktop = new GuiWindow( this, decl.Desktop, null );
		foreach ( var window in Desktop.All )
			windows.TryAdd( window.Name, window );
		Desktop.Assign();
	}

	public IEnumerable<GuiWindow> Windows => Desktop.All;

	/// <summary>What windows draw with; one that has none of them, and that no script gives any, only holds others.</summary>
	static readonly HashSet<string> DrawnProperties = ["background", "backcolor", "bordersize", "bordercolor", "text"];

	HashSet<GuiWindow> drawing;

	/// <summary>Whether a window can ever draw anything itself: the file gives it, or a script can set, something it draws with.</summary>
	public bool CanDraw( GuiWindow window )
	{
		if ( drawing is null )
		{
			drawing = [];
			foreach ( var w in Windows )
			{
				if ( w.Decl.Properties.Any( x => DrawnProperties.Contains( x.Name ) ) )
					drawing.Add( w );
				var scripts = w.Decl.Timeline.Select( x => x.Script ).Concat( w.Decl.Events.Values ).Concat( w.Decl.NamedEvents.Values );
				foreach ( var command in scripts.SelectMany( Flatten ) )
				{
					var target = command switch { GuiCommand.Set s => s.Target, GuiCommand.Transition t => t.Target, _ => default };
					if ( target.Name is null || target.IsState || !DrawnProperties.Contains( target.Name ) )
						continue;
					if ( (target.Window is null ? w : FindWindow( target.Window )) is { } set )
						drawing.Add( set );
				}
			}
		}
		return drawing.Contains( window );
	}

	static IEnumerable<GuiCommand> Flatten( GuiCommand[] script ) =>
		script.SelectMany( x => x is GuiCommand.If branch ? Flatten( branch.Then ).Concat( Flatten( branch.Else ) ) : [x] );

	public GuiWindow FindWindow( string name ) => windows.GetValueOrDefault( name );

	/// <summary>The time materials are drawn at, in milliseconds, which goes on every frame between ticks.</summary>
	public float DrawTime { get; private set; }

	/// <summary>Runs it at a time in milliseconds. Gives whether it ran, which is at most every 16 ms, as in the game.</summary>
	public bool Tick( float time )
	{
		DrawTime = time;
		if ( !Desktop.WouldTick( time ) )
			return false;
		Time = time;
		return Desktop.Tick( time );
	}

	/// <summary>
	/// The variable a name means, from a window: <c>Window::name</c> in that window, otherwise one of the window's own.
	/// The GUI's state isn't a variable (see <see cref="ReadState"/>).
	/// </summary>
	public GuiVariable Find( GuiWindow from, GuiRef name, bool make = false )
	{
		if ( name.IsState )
			return null;
		var window = name.Window is null ? from : FindWindow( name.Window );
		return window?.Get( name.Name, make );
	}

	public float ReadState( GuiRef name, int part )
	{
		return name.IsState ? State.Number( name.Name, part ) : 0;
	}

	/// <summary>A script's <c>set</c>: of the GUI's state for <c>gui::</c>, otherwise of a window's variable.</summary>
	public void Set( GuiWindow from, GuiRef target, string value )
	{
		if ( target.IsState )
		{
			State.Set( target.Name, value );
			return;
		}
		Find( from, target, make: true )?.Set( value, this, from );
	}
}
