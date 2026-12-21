using System.Text.Json.Nodes;
using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// A window of a running GUI: its variables, its timeline and the windows inside it. Made from a
/// <see cref="GuiWindowDecl"/>, one per GUI that's shown. How it runs is from Doom3.exe (window Time 0x54f440,
/// timeline 0x5447f0, resetTime 0x542030, client rects 0x5419d0, Redraw 0x54fe40).
/// </summary>
public sealed class GuiWindow : IGuiScope
{
	/// <summary>Properties that are vectors of four; the rest are numbers, but for <see cref="TextProperties"/>.</summary>
	static readonly HashSet<string> VectorProperties = ["rect", "forecolor", "backcolor", "bordercolor", "matcolor", "hovercolor", "shear"];

	static readonly HashSet<string> TextProperties = ["text", "background", "font", "comment", "name", "cvar", "choices", "values", "listname",
		"gui", "cvargroups", "play", "model", "anim", "choicevar", "thumbshader", "cursorvar", "liststyle", "tabstops", "tabaligns",
		"tabtypes", "tabiconsizes", "tabiconvoffset", "focuscolor", "cmd", "updategroup", "lightcolor", "bind", "seperatorlines"];

	public GuiInstance Gui { get; }
	public GuiWindowDecl Decl { get; }
	public GuiWindow Parent { get; }
	public List<GuiWindow> Children { get; } = [];
	public string Name => Decl.Name;

	readonly Dictionary<string, GuiVariable> variables = [];
	readonly bool[] pending;
	float timelineStart = float.NaN;
	float lastTime = float.NegativeInfinity;

	// Read every frame for drawing, so kept rather than looked up.
	public GuiVariable RectVar { get; }
	public GuiVariable Visible { get; }
	public GuiVariable ForeColor { get; }
	public GuiVariable BackColor { get; }
	public GuiVariable BorderColor { get; }
	public GuiVariable MatColor { get; }
	public GuiVariable Background { get; }
	public GuiVariable Text { get; }
	public GuiVariable TextScale { get; }
	public GuiVariable Rotate { get; }
	public GuiVariable Shear { get; }
	public GuiVariable NoTime { get; }

	public GuiWindow( GuiInstance gui, GuiWindowDecl decl, GuiWindow parent )
	{
		Gui = gui;
		Decl = decl;
		Parent = parent;
		pending = new bool[decl.Timeline.Count];
		Array.Fill( pending, true );

		// Defaults for what's drawn. Not checked against the game: text scale 0.35, white text and material, the rest
		// zero and visible.
		RectVar = Add( "rect", new GuiVariable( GuiVariableKind.Vector ) );
		Visible = Add( "visible", new GuiVariable( GuiVariableKind.Number, 1 ) );
		ForeColor = Add( "forecolor", new GuiVariable( GuiVariableKind.Vector, 1, 1, 1, 1 ) );
		BackColor = Add( "backcolor", new GuiVariable( GuiVariableKind.Vector ) );
		BorderColor = Add( "bordercolor", new GuiVariable( GuiVariableKind.Vector ) );
		MatColor = Add( "matcolor", new GuiVariable( GuiVariableKind.Vector, 1, 1, 1, 1 ) );
		Background = Add( "background", new GuiVariable( "" ) );
		Text = Add( "text", new GuiVariable( "" ) );
		TextScale = Add( "textscale", new GuiVariable( GuiVariableKind.Number, 0.35f ) );
		Rotate = Add( "rotate", new GuiVariable( GuiVariableKind.Number ) );
		Shear = Add( "shear", new GuiVariable( GuiVariableKind.Vector ) );
		NoTime = Add( "notime", new GuiVariable( GuiVariableKind.Number ) );
		Add( "matscalex", new GuiVariable( GuiVariableKind.Number, 1 ) );
		Add( "matscaley", new GuiVariable( GuiVariableKind.Number, 1 ) );
		Add( "font", new GuiVariable( "" ) );

		foreach ( var child in decl.Children )
			Children.Add( new GuiWindow( gui, child, this ) );
	}

	GuiVariable Add( string name, GuiVariable variable )
	{
		variables[name] = variable;
		return variable;
	}

	static GuiVariable Make( string name, int declaredParts )
	{
		if ( TextProperties.Contains( name ) )
			return new GuiVariable( "" );
		return declaredParts > 1 || VectorProperties.Contains( name )
			? new GuiVariable( GuiVariableKind.Vector )
			: new GuiVariable( GuiVariableKind.Number );
	}

	/// <summary>
	/// Gives the variables the values the file gives them in its order, once all windows exist so they can follow each
	/// other. Declared variables (<c>float "ddset" 1</c>) get theirs like any other; one that an expression of the
	/// window names bare is set to 0 where that expression is (<see cref="GuiWindowDecl.Resets"/>), which is why
	/// storagecontrol.gui's <c>runonce</c>, declared 1 and read as <c>if ("runonce" == 0)</c>, starts at 0.
	/// </summary>
	internal void Assign()
	{
		var properties = Decl.Properties;
		int reset = 0;
		for ( int i = 0; i <= properties.Count; i++ )
		{
			for ( ; reset < Decl.Resets.Count && Decl.Resets[reset].Before == i; reset++ )
			{
				var name = Decl.Resets[reset].Name;
				if ( !variables.TryGetValue( name, out var variable ) )
					variables[name] = variable = Make( name, Decl.Declared.GetValueOrDefault( name ) );
				variable.Reset();
			}
			if ( i == properties.Count )
				break;
			var (property, value) = properties[i];
			if ( !variables.TryGetValue( property, out var assigned ) )
				variables[property] = assigned = Make( property, Decl.Declared.GetValueOrDefault( property ) );
			assigned.Assign( value, Gui, this );
		}
		foreach ( var child in Children )
			child.Assign();
	}

	/// <summary>A variable of this window by name, made (as a number, or text for those that are) if it isn't there.</summary>
	public GuiVariable Get( string name, bool make = false )
	{
		if ( variables.TryGetValue( name, out var variable ) )
			return variable;
		return make ? variables[name] = Make( name, 0 ) : null;
	}

	public float Time => Gui.Time;

	public float Read( GuiRef variable, int part ) => Gui.Find( this, variable ) is { } found ? found.Read( Gui, part ) : Gui.ReadState( variable, part );

	public IEnumerable<GuiWindow> All => Children.SelectMany( x => x.All ).Prepend( this );

	/// <summary>
	/// Whether it and what's in it are left out of <see cref="Tick"/>: for a GUI of which only some windows are shown (the
	/// HUD's notices, <c>Doom3Hud</c>), so the rest cost nothing and play none of their timelines' sounds.
	/// </summary>
	public bool Skipped { get; set; }

	/// <summary>Whether <see cref="Tick"/> would run at this time.</summary>
	internal bool WouldTick( float time ) => time - lastTime >= 16;

	/// <summary>
	/// Runs it at the GUI's time, as Doom3.exe's window Time does: at most every 16 ms, first what's bound to
	/// expressions, then <c>onEvent</c>, transitions, the timeline, and then the windows inside it.
	/// </summary>
	/// <returns>Whether it ran (it may have changed).</returns>
	public bool Tick( float time )
	{
		if ( Skipped || time - lastTime < 16 )
			return false;
		lastTime = time;

		foreach ( var variable in variables.Values )
		{
			if ( variable.IsDynamic )
				variable.Update( Gui, this, time );
		}
		// The game works out the window's expressions here, which makes them the ones an if would reuse.
		if ( HasRegisters )
			EvaluateRegisters();
		RunTransitions( time );
		if ( Decl.Events.TryGetValue( "onevent", out var everyFrame ) )
			Run( everyFrame );
		RunTimeline( time );
		// The game updates a list when the state changes; here it's looked at every tick.
		if ( IsList )
			UpdateList();
		foreach ( var child in Children )
			child.Tick( time );
		return true;
	}

	sealed record Transition( GuiVariable Variable, float[] From, float[] To, float Start, float Duration, float Accel, float Decel );

	/// <summary>The transitions its scripts started, of its own variables or other windows'.</summary>
	readonly List<Transition> transitions = [];

	/// <summary>
	/// From 0x549040: each transition the window's scripts started moves its variable, and one that's done puts its end
	/// value back every tick until all of them are done, when they're dropped together. So a <c>set</c> of a variable
	/// whose transition is done doesn't last while another of the window's is still going: the PDA's tab highlight
	/// stays because the tab's 350 ms transitions outlast the 300 ms <c>set</c> that would hide it (checked with dhewm3
	/// on pda.gui copies and test GUIs).
	/// </summary>
	void RunTransitions( float time )
	{
		if ( transitions.Count == 0 )
			return;
		bool done = true;
		foreach ( var t in transitions )
		{
			float fraction = t.Duration <= 0 ? 1 : Math.Clamp( (time - t.Start) / t.Duration, 0, 1 );
			if ( time - t.Start < t.Duration )
				done = false;
			t.Variable.MoveBetween( t.From, t.To, GuiVariable.Ease( fraction, t.Accel, t.Decel ) );
		}
		if ( done )
			transitions.Clear();
	}

	/// <summary>
	/// From 0x5447f0: the timeline starts at the GUI's time when it's first run. Each <c>onTime</c> that's due and
	/// hasn't run since the last reset runs, all those that are due at once, in order. Nothing runs while
	/// <c>notime</c> is set.
	/// </summary>
	void RunTimeline( float time )
	{
		if ( NoTime[0] != 0 || pending.Length == 0 )
			return;
		if ( float.IsNaN( timelineStart ) )
			timelineStart = time;
		for ( int i = 0; i < pending.Length; i++ )
		{
			if ( !pending[i] || time - timelineStart < Decl.Timeline[i].Time )
				continue;
			pending[i] = false;
			Run( Decl.Timeline[i].Script );
		}
	}

	/// <summary>From 0x542030: the timeline starts again from <paramref name="at"/> milliseconds in, and <c>notime</c> is cleared.</summary>
	public void ResetTime( float at )
	{
		timelineStart = Gui.Time - at;
		for ( int i = 0; i < pending.Length; i++ )
		{
			if ( Decl.Timeline[i].Time >= at )
				pending[i] = true;
		}
		NoTime.Set( "0", Gui, this );
	}

	// ---- Saves

	/// <summary>
	/// What has changed since it was made, or null: its variables that scripts set (<c>vars</c>), how long its timeline has
	/// run (<c>elapsed</c>) and which of its scripts have (<c>done</c>), and the <c>transitions</c> its scripts started
	/// that are still kept, each with how long it has run. Those go on after a load, as Doom3.exe writes them (0x5426c0)
	/// and finds their variables again (0x542df0; from reading, not run). In dhewm3 one stops where it was.
	/// </summary>
	internal JsonObject WriteState( float now )
	{
		var json = new JsonObject();
		var vars = new JsonObject();
		foreach ( var (name, variable) in variables )
			if ( variable.Saved( Gui ) is { } value )
				vars[name] = value;
		if ( vars.Count > 0 )
			json["vars"] = vars;
		if ( !float.IsNaN( timelineStart ) )
		{
			json["elapsed"] = now - timelineStart;
			json["done"] = new JsonArray( Enumerable.Range( 0, pending.Length ).Where( i => !pending[i] ).Select( i => (JsonNode)i ).ToArray() );
		}
		if ( transitions.Select( x => WriteTransition( x, now ) ).Where( x => x is not null ).ToArray() is { Length: > 0 } written )
			json["transitions"] = new JsonArray( written );
		return json.Count > 0 ? json : null;
	}

	/// <summary>A transition with the window and name of its variable, or null if no window has that variable any more.</summary>
	JsonNode WriteTransition( Transition t, float now )
	{
		var windows = Gui.Windows.ToArray();
		int window = Array.FindIndex( windows, x => x.variables.ContainsValue( t.Variable ) );
		// Not kept rather than lose the whole map part of the save over it.
		if ( window < 0 )
			return null;
		return new JsonObject
		{
			["window"] = window,
			["var"] = windows[window].variables.First( x => x.Value == t.Variable ).Key,
			["from"] = new JsonArray( t.From.Select( x => (JsonNode)x ).ToArray() ),
			["to"] = new JsonArray( t.To.Select( x => (JsonNode)x ).ToArray() ),
			["elapsed"] = now - t.Start,
			["duration"] = t.Duration,
			["accel"] = t.Accel,
			["decel"] = t.Decel,
		};
	}

	Transition ReadTransition( JsonNode json, float now )
	{
		var variable = Gui.Windows.ElementAt( (int)json["window"] ).Get( (string)json["var"], make: true );
		var ends = new[] { json["from"], json["to"] }.Select( x => x.AsArray().Select( v => (float)v ).ToArray() ).ToArray();
		if ( variable.Kind == GuiVariableKind.Text || ends.Any( x => x.Length != variable.Parts ) )
			throw new System.IO.InvalidDataException( $"a transition of {json["var"]}, which it doesn't fit" );
		return new Transition( variable, ends[0], ends[1], now - (float)json["elapsed"], (float)json["duration"], (float)json["accel"], (float)json["decel"] );
	}

	internal void LoadState( JsonObject json, float now )
	{
		foreach ( var (name, value) in json["vars"] as JsonObject ?? [] )
			Get( name, make: true ).Set( (string)value, Gui, this );
		foreach ( var transition in json["transitions"] as JsonArray ?? [] )
			transitions.Add( ReadTransition( transition, now ) );
		if ( json["elapsed"] is not { } elapsed )
			return;
		timelineStart = now - (float)elapsed;
		foreach ( var i in json["done"].AsArray() )
			pending[(int)i] = false;
	}

	/// <summary>Whether it's shown and takes events (<c>visible</c> and not <c>noevents</c>).</summary>
	bool TakesEvents => Visible[0] != 0 && (Get( "noevents" )?[0] ?? 0) == 0;

	/// <summary>
	/// How far its children are moved in by its border, as <see cref="GuiPanel"/> draws them (from 0x5419d0, with a
	/// border that's drawn).
	/// </summary>
	float Inset => Get( "bordersize" ) is { } border && border[0] > 0 && BorderColor[3] > 0 ? border[0] : 0;

	bool? isSimple;

	/// <summary>
	/// Whether the game makes it a simple window, which is only drawn and never hears of the cursor or clicks
	/// (idWindow::IsSimple, Doom3.exe 0x542ff0): it has no windows inside it, none of the eleven event scripts, no
	/// <c>onTime</c>, and no expressions to work out. Two flags it also checks (0x180) aren't set by anything in a file.
	/// Not checked: whether <c>onNamedEvent</c> counts (here a window with one isn't simple), and which values count as
	/// expressions (here anything but a constant or one variable). Only a <c>windowDef</c> can be one: the other kinds are
	/// their own classes, and a <c>listDef</c> with no scripts still takes clicks in dhewm3 (test GUI scroll.gui's L2).
	/// </summary>
	internal bool IsSimple => isSimple ??= Decl.Kind == "windowdef" && Children.Count == 0 && Decl.Events.Count == 0 && Decl.NamedEvents.Count == 0
		&& Decl.Timeline.Count == 0 && !Decl.Properties.Any( x => x.Value.Parts.Any( p => p is not (GuiExpression.Constant or GuiExpression.Variable) ) );

	/// <summary>Where its rect is on the GUI's 640 by 480: its own rect moved by its parents' client rects.</summary>
	public Rect ScreenRect
	{
		get
		{
			float x = RectVar[0], y = RectVar[1];
			for ( var parent = Parent; parent is not null; parent = parent.Parent )
			{
				float inset = parent.Inset;
				x += parent.RectVar[0] + inset;
				y += parent.RectVar[1] + inset;
			}
			return new Rect( x, y, RectVar[2], RectVar[3] );
		}
	}

	/// <summary>
	/// Whether a point of the GUI is on its rect, as idRectangle's Contains (0x5385c0): edges included, nothing for a
	/// rect of no size, and nothing for a negative width or height (mirrored windows never take the cursor).
	/// </summary>
	public bool Contains( float x, float y )
	{
		var rect = ScreenRect;
		if ( rect.Width == 0 && rect.Height == 0 )
			return false;
		return x >= rect.Left && rect.Left + rect.Width >= x && y >= rect.Top && rect.Top + rect.Height >= y;
	}

	/// <summary>The child that the cursor was last over (the game's overChild).</summary>
	GuiWindow over;

	/// <summary>
	/// Whether the cursor is the hand while it's on this window: PostParse (Doom3.exe 0x541c40) sets the window's cursor
	/// byte (0xd2) to the hand for a window with <c>onAction</c>. Nothing else in Doom3.exe writes that byte (the
	/// constructor clears it, savegames keep it), and no <c>cursor</c> key is read from a file.
	/// </summary>
	bool ShowsHand => Decl.Events.ContainsKey( "onaction" );

	/// <summary>
	/// Whether the cursor is the hand with the cursor at a point, from RouteMouseCoords (0x548060): the topmost child that's
	/// shown, takes events and has the point gives the GUI its cursor (0x54822c, before it's entered or exited), then the
	/// same happens in that child, so the deepest such window decides; with none, the arrow (each event starts with it,
	/// 0x54f5b4). The game gets that deep one level a move, and moves the cursor every frame a GUI is focused; this goes
	/// straight down and changes nothing, so each player's own cursor can be drawn from it.
	/// </summary>
	internal bool HandAt( float x, float y )
	{
		bool hand = false;
		for ( var window = this; window is not null; )
		{
			GuiWindow next = null;
			for ( int i = window.Children.Count - 1; i >= 0; i-- )
			{
				var child = window.Children[i];
				if ( child.IsSimple || !child.TakesEvents || !child.Contains( x, y ) )
					continue;
				next = child;
				hand = child.ShowsHand;
				break;
			}
			window = next;
		}
		return hand;
	}

	/// <summary>
	/// The cursor moved, from RouteMouseCoords (Doom3.exe 0x548060). The topmost child that's shown, takes events and has
	/// the cursor is the one; if it isn't the child the cursor was over, that one's <c>onMouseExit</c> runs and
	/// this one's <c>onMouseEnter</c>, and that's all for this move (the windows inside it hear of the cursor on the next
	/// move); if it is, the move goes on into it. With no such child, the one it was over has <c>onMouseExit</c>. Which
	/// cursor that shows is <see cref="HandAt"/>.
	/// </summary>
	internal void RouteMouse( float x, float y )
	{
		for ( int i = Children.Count - 1; i >= 0; i-- )
		{
			var child = Children[i];
			if ( child.IsSimple || !child.TakesEvents || !child.Contains( x, y ) )
				continue;
			if ( child != over )
			{
				over?.MouseExit();
				over = child;
				child.MouseEnter();
				return;
			}
			child.RouteMouse( x, y );
			return;
		}
		if ( over is not null )
		{
			over.MouseExit();
			over = null;
		}
	}

	/// <summary>From 0x5414d0 and 0x5414f0: the events run unless it's <c>noevents</c>.</summary>
	void MouseEnter()
	{
		if ( (Get( "noevents" )?[0] ?? 0) == 0 )
			RunEvent( "onmouseenter" );
	}

	void MouseExit()
	{
		if ( (Get( "noevents" )?[0] ?? 0) == 0 )
			RunEvent( "onmouseexit" );
	}

	/// <summary>
	/// The first mouse button went down or up, from window HandleEvent (0x54f520). The children that are shown, take events
	/// and have the cursor hear of it first, topmost first, and the windows in them before them; the first of all those
	/// windows with <c>onAction</c> (<c>onActionRelease</c> when it goes up) runs it, and no other does. Once a child's
	/// scripts have given the game a command, nothing else hears of it.
	/// </summary>
	/// <param name="ran">Whether a window has run its script already in this event.</param>
	internal void MouseButton( bool down, float x, float y, ref bool ran )
	{
		if ( !TakesEvents )
			return;
		for ( int i = Children.Count - 1; i >= 0; i-- )
		{
			var child = Children[i];
			if ( child.IsSimple || !child.TakesEvents || !child.Contains( x, y ) )
				continue;
			int before = Gui.CommandLength;
			child.MouseButton( down, x, y, ref ran );
			if ( Gui.CommandLength != before )
				return;
		}
		// From 0x54f520: a window that can take focus (lists and edit fields) takes it when it's clicked, and then hears
		// of the keys and the wheel.
		if ( down && (IsList || IsEdit) && Contains( x, y ) )
			Gui.Focused ??= this;
		// A list or edit field's scroll bar takes the click and is dragged (it's the game's _scrollerWinV child); the
		// list's onAction still runs, but its selection stays (seen in dhewm3). Otherwise a list takes the row under the
		// cursor as its selection before its onAction runs (the PDA's lists read it in their onAction through the game's
		// updatepda).
		// The scroll bar is the list's or edit field's child, and the click reaches it through them, so they keep the
		// focus: the slider only takes the mouse's capture (it sets 0x4000, 0x53de3e, which 0x54f6ea captures for), never
		// the focus (SetFocus 0x540df0 wants 0x800, which edit fields, 0x523e07, and lists, 0x53741e, set and it doesn't).
		if ( down && !ran && Contains( x, y ) && (IsList || IsEdit) && ScrollerAt( x, y ) )
		{
			Gui.Dragging = this;
			DragScroller( y );
		}
		else if ( down && !ran && IsList && Contains( x, y ) )
			SelectRowAt( y );
		if ( !ran && Decl.Events.TryGetValue( down ? "onaction" : "onactionrelease", out var script ) )
		{
			ran = true;
			Run( script );
		}
	}

	// ---- listDef: a list of rows the game gives through the GUI's state (the PDA's PDAs, emails, audio logs and videos).

	/// <summary>Whether it's a <c>listDef</c>.</summary>
	public bool IsList => Decl.Kind == "listdef";

	/// <summary>The list's <c>listName</c>: its rows are the state's <c>&lt;listName&gt;_item_&lt;n&gt;</c> and its selection <c>&lt;listName&gt;_sel_0</c>.</summary>
	public string ListName => IsList ? Get( "listname" )?.ReadText( Gui ) ?? "" : "";

	/// <summary>The most rows read (the PDA's lists are cleared up to 128 by the game).</summary>
	public const int MaxListRows = 128;

	/// <summary>The list's rows: its items from the state, up to the first that's missing or empty.</summary>
	public int ListCount()
	{
		var name = ListName;
		if ( name.Length == 0 )
			return 0;
		int count = 0;
		while ( count < MaxListRows && Gui.State.Get( $"{name}_item_{count}" ).Length > 0 )
			count++;
		return count;
	}

	public string ListItem( int row ) => Gui.State.Get( $"{ListName}_item_{row}" );

	/// <summary>The selected row, or -1.</summary>
	public int ListSelection => Lexer.TryParse( Gui.State.Get( $"{ListName}_sel_0" ), out float sel ) ? (int)sel : -1;

	/// <summary>Whether it's an <c>editDef</c>.</summary>
	public bool IsEdit => Decl.Kind == "editdef";

	string fontName;
	GuiFont font;

	/// <summary>Its <c>font</c>, through <see cref="GuiInstance.Fonts"/>, or null.</summary>
	public GuiFont Font
	{
		get
		{
			var name = Get( "font" )?.ReadText( Gui );
			if ( !string.Equals( name, fontName, StringComparison.Ordinal ) )
			{
				fontName = name;
				font = Gui.Fonts?.Invoke( name );
			}
			return font;
		}
	}

	/// <summary>
	/// The height of a line of its text, from MaxCharHeight (0x520ef0): the font's tallest glyph at its text scale,
	/// rounded. A list's rows are this far apart (Draw 0x5374e0, measured in dhewm3: 14 for fonts/an at 0.25).
	/// </summary>
	public int LineHeight
	{
		get
		{
			if ( Font is not { } f )
				return 16;
			var size = f.For( TextScale[0] );
			return Math.Max( (int)MathF.Round( TextScale[0] * size.GlyphScale * size.MaxHeight ), 1 );
		}
	}

	/// <summary>Its client rect in its own coordinates: moved in by a border that's drawn (0x5419d0).</summary>
	public Rect ClientRect
	{
		get
		{
			float inset = Inset;
			return new Rect( inset, inset, RectVar[2] - inset * 2, RectVar[3] - inset * 2 );
		}
	}

	/// <summary>Where its text goes in its own coordinates: its client rect moved in 2 and by textalignx and textaligny (0x5419d0).</summary>
	public Rect TextRect
	{
		get
		{
			float inset = Inset;
			float alignX = Get( "textalignx" )?[0] ?? 0, alignY = Get( "textaligny" )?[0] ?? 0;
			return new Rect( inset + 2 + alignX, inset + 2 + alignY, RectVar[2] - inset - 2, RectVar[3] - inset - 2 );
		}
	}

	// ---- Scroll bars: the _scrollerWinV a list or edit field makes for itself (InitScroller 0x535540, a slider: vtable
	// 0x77ca1c), 16 wide down its client rect's right side, drawn only while it has something to scroll (0x53d8d0).

	/// <summary>How wide the scroll bar is, and its thumb's size.</summary>
	public const float ScrollerSize = 16;

	/// <summary>The scroll bar's value: the list's top row, or the edit field's first line.</summary>
	public float Scroll { get; private set; }

	/// <summary>The most <see cref="Scroll"/> can be; 0 when there's nothing to scroll and no scroll bar.</summary>
	public float ScrollRange { get; private set; }

	/// <summary>The scroll bar in its own coordinates.</summary>
	public Rect ScrollerRect
	{
		get
		{
			var client = ClientRect;
			return new Rect( client.Left + client.Width - ScrollerSize, client.Top, ScrollerSize, client.Height );
		}
	}

	/// <summary>Where the thumb's top is in its own coordinates, from the slider's Draw (0x53e230).</summary>
	public float ThumbTop
	{
		get
		{
			var bar = ScrollerRect;
			float fraction = ScrollRange > 0 ? Math.Clamp( Scroll / ScrollRange, 0, 1 ) : 0;
			return bar.Top + fraction * (bar.Height - ScrollerSize);
		}
	}

	void SetScroll( float value ) => Scroll = Math.Clamp( value, 0, MathF.Max( ScrollRange, 0 ) );

	/// <summary>The list or edit field, here or inside, whose drawn scroll bar is at a point of the GUI (the frontmost), or null.</summary>
	internal GuiWindow ScrollerUnder( float x, float y )
	{
		if ( Visible[0] == 0 || !TakesEvents )
			return null;
		for ( int i = Children.Count - 1; i >= 0; i-- )
		{
			if ( !Children[i].IsSimple && Children[i].ScrollerUnder( x, y ) is { } found )
				return found;
		}
		return (IsList || IsEdit) && Contains( x, y ) && ScrollerAt( x, y ) ? this : null;
	}

	/// <summary>Whether a point of the GUI is on its scroll bar while it's drawn.</summary>
	bool ScrollerAt( float x, float y )
	{
		if ( ScrollRange <= 0 )
			return false;
		var screen = ScreenRect;
		var bar = ScrollerRect;
		float left = screen.Left + bar.Left, top = screen.Top + bar.Top;
		return x >= left && x <= left + bar.Width && y >= top && y <= top + bar.Height;
	}

	/// <summary>
	/// The scroll bar's thumb is put under the cursor, as the slider's RouteMouseCoords does (0x53e4f0) while it's held:
	/// the thumb's middle follows the cursor along the bar, less half a thumb at each end, in whole steps.
	/// </summary>
	internal void DragScroller( float y )
	{
		var bar = ScrollerRect;
		float travel = bar.Height - ScrollerSize;
		if ( travel <= 0 || ScrollRange <= 0 )
			return;
		float fraction = Math.Clamp( (y - (ScreenRect.Top + bar.Top + ScrollerSize / 2)) / travel, 0, 1 );
		SetScroll( MathF.Round( fraction * ScrollRange ) );
	}

	/// <summary>
	/// The second mouse button went down on its scroll bar (the slider's HandleEvent 0x53e070): a step on if the cursor is
	/// below the thumb's top, a step back if it's above. The step is 1, a row or a line (SetRange 0x53d8a0 from the list's
	/// 0x5380a0 and the edit field's 0x5238f3). The window code also captures the mouse for the slider on this button
	/// (0x54f94c); whether a held second button then drags the thumb isn't followed here.
	/// </summary>
	internal void ScrollerClick2( float y )
	{
		if ( ScrollRange <= 0 )
			return;
		float thumb = ScreenRect.Top + ThumbTop;
		if ( y > thumb )
			SetScroll( Scroll + 1 );
		else if ( y < thumb )
			SetScroll( Scroll - 1 );
	}

	/// <summary>The rows it shows at once: as many whole rows as its text rect has room for (HandleEvent 0x535990).</summary>
	public int ListVisibleRows => Math.Max( (int)(TextRect.Height / LineHeight), 0 );

	/// <summary>The top row shown.</summary>
	public int ListTop => (int)Scroll;

	/// <summary>The selection as the list last saw it, to tell when the game gives it another.</summary>
	string seenSelection;

	/// <summary>
	/// From UpdateList (0x537c20), which runs when it's activated and when the game changes the state: the scroll bar can
	/// go as far as shows the last row at the bottom plus one more (0 with them all shown), and keeps its place, but for
	/// going past the last row. When the state gives it another selection, a selection further down than the rows shown
	/// puts the top row half the rows shown above it, and any other the top row at the top. That's what dhewm3 does (test
	/// GUI scroll.gui with 6 and 4 rows shown and selections 3 to 14; it isn't redone after the scroll bar moves), but it
	/// wasn't found in Doom3.exe's list code.
	/// </summary>
	internal void UpdateList()
	{
		int count = ListCount(), visible = ListVisibleRows;
		ScrollRange = count >= visible ? count - visible + 1 : 0;
		var selection = Gui.State.Get( $"{ListName}_sel_0" );
		if ( !string.Equals( selection, seenSelection, StringComparison.Ordinal ) )
		{
			seenSelection = selection;
			int row = ListSelection;
			Scroll = row > visible ? row - visible / 2 : 0;
		}
		Scroll = MathF.Max( MathF.Min( Scroll, count - 1 ), 0 );
	}

	/// <summary>
	/// The row under a point picks it as the selection, from HandleEvent (0x535990): rows start 3 below the text rect's
	/// top, and a point below the last row picks the last one. Then the rows scroll to show it.
	/// </summary>
	void SelectRowAt( float y )
	{
		int count = ListCount();
		if ( count == 0 )
			return;
		int row = (int)((y - ScreenRect.Top - 3) / LineHeight) + ListTop;
		if ( row < 0 || row >= count )
			row = count - 1;
		Select( row, count );
	}

	/// <summary>
	/// Makes a row the selection, keeping a row shown above and below it as far as can be (HandleEvent 0x535d11 on):
	/// checked in dhewm3 by clicking the top and bottom rows shown.
	/// </summary>
	void Select( int row, int count )
	{
		row = Math.Clamp( row, 0, count - 1 );
		seenSelection = row.ToString();
		Gui.State.Set( $"{ListName}_sel_0", seenSelection );
		Gui.State.Set( $"{ListName}_numsel", "1" );
		UpdateList();
		if ( ScrollRange <= 0 )
		{
			Scroll = 0;
			return;
		}
		int top = ListTop;
		if ( top > row - 1 )
			top = row - 1;
		if ( top < row - ListVisibleRows + 2 )
			top = row - ListVisibleRows + 2;
		top = Math.Max( Math.Min( top, count - 2 ), 0 );
		SetScroll( top );
	}

	/// <summary>
	/// A key went down while it has focus. <paramref name="ctrl"/>: a Ctrl key is held.
	/// <list type="bullet">
	/// <item>A list (HandleEvent 0x535990): the wheel is the up and down arrows (0x535a4b..0x535a78), which move the
	/// selection a row, page up and down half the rows shown; then its <c>onAction</c> runs, as the list makes it do for
	/// any key but the first mouse button.</item>
	/// <item>An edit field (HandleEvent 0x524470): Ctrl with the up or down arrow moves its scroll bar a line (0x524b0f..
	/// 0x524b36 and 0x524b95..0x524bbc: the scroll bar's value ± 1.0, 0x74bedc). Without Ctrl the arrows, Home and End
	/// move the text cursor, which a read-only field (the PDA's) puts back to none before it scrolls to it
	/// (UpdateScroller 0x5235f0..0x52360a, and 0x52392d skips the scrolling to the cursor when read-only), so they don't
	/// scroll it. The mount has no editing, so editable fields ignore those keys too. It has no case for the wheel: in
	/// all of Doom3.exe only the list (and the console, 0x4291c8) compares a key with the wheel's.</item>
	/// </list>
	/// Gives whether it took the key.
	/// </summary>
	internal bool Key( GuiKey key, bool ctrl = false )
	{
		if ( IsEdit && TakesEvents )
		{
			if ( !ctrl || key is not (GuiKey.Up or GuiKey.Down) )
				return false;
			SetScroll( Scroll + (key == GuiKey.Down ? 1 : -1) );
			return true;
		}
		if ( !IsList || !TakesEvents )
			return false;
		int count = ListCount();
		if ( count == 0 )
			return true;
		int step = key switch
		{
			GuiKey.Up or GuiKey.WheelUp => -1,
			GuiKey.Down or GuiKey.WheelDown => 1,
			GuiKey.PageUp => -(ListVisibleRows / 2),
			GuiKey.PageDown => ListVisibleRows / 2,
			_ => 0,
		};
		if ( step == 0 )
			return false;
		int selected = ListSelection;
		Select( (selected < 0 ? 0 : selected) + step, count );
		if ( Decl.Events.TryGetValue( "onaction", out var script ) )
			Run( script );
		return true;
	}

	// ---- Edit fields: what's drawn sets how far the text can scroll.

	/// <summary>The length of the edit field's text as it last laid it out, which puts it back at its top when its length changes (Draw 0x524170).</summary>
	int editTextLength = -1;

	/// <summary>
	/// Its wrapped text's lines are known, from UpdateScroller (0x5235f0): it shows as many whole lines as fit, lines being
	/// the font's height plus 5 apart, and scrolls as far as shows the last line one above the bottom (as dhewm3 does at
	/// the end of a long email). Called by whoever lays its text out, with the text's length.
	/// </summary>
	public void SetEditLines( int lines, int visible, int textLength )
	{
		if ( textLength != editTextLength )
		{
			editTextLength = textLength;
			Scroll = 0;
		}
		ScrollRange = lines >= visible ? lines - visible + 1 : 0;
		SetScroll( Scroll );
	}

	/// <summary>Whether it or a window inside it has <c>onAction</c>, which is what makes a GUI interactive (0x543050).</summary>
	internal bool HasAction => Decl.Events.ContainsKey( "onaction" ) || Children.Any( x => x.HasAction );

	/// <summary>From 0x5443c0: <c>onActivate</c> or <c>onDeactivate</c> runs in it, then in the windows inside it.</summary>
	internal void Activate( bool active )
	{
		RunEvent( active ? "onactivate" : "ondeactivate" );
		// A list's Activate (0x5383b0) updates it too.
		if ( active && IsList )
			UpdateList();
		foreach ( var child in Children )
			child.Activate( active );
	}

	/// <summary>From 0x541510: <c>onTrigger</c> runs in it, then in the windows inside it.</summary>
	internal void Trigger()
	{
		RunEvent( "ontrigger" );
		foreach ( var child in Children )
			child.Trigger();
	}

	/// <summary>
	/// A word of a script's command as the game reads it: a variable's value when it names one (<c>gui::gui_parm5</c>,
	/// <c>$name</c>), otherwise the word itself.
	/// </summary>
	string Resolve( string word )
	{
		if ( string.IsNullOrEmpty( word ) || !word.StartsWith( '$' ) && !word.StartsWith( "gui::", StringComparison.OrdinalIgnoreCase ) )
			return word ?? "";
		var name = GuiRef.Parse( word );
		if ( name.IsState )
			return Gui.State.Get( name.Name );
		return Gui.Find( this, name )?.ReadText( Gui ) ?? word;
	}

	/// <summary>Runs one of its events, if it has it (<c>onaction</c>, <c>onmouseenter</c> …).</summary>
	public bool RunEvent( string name )
	{
		if ( !Decl.Events.TryGetValue( name, out var script ) )
			return false;
		Run( script );
		return true;
	}

	public bool RunNamedEvent( string name )
	{
		bool ran = false;
		if ( Decl.NamedEvents.TryGetValue( name.ToLowerInvariant(), out var script ) )
		{
			Run( script );
			ran = true;
		}
		foreach ( var child in Children )
			ran |= child.RunNamedEvent( name );
		return ran;
	}

	public void Run( GuiCommand[] script )
	{
		foreach ( var command in script )
		{
			switch ( command )
			{
				// From the set command (0x5338e0): setting cmd gives the game a command, made of the value's words.
				case GuiCommand.Set set when !set.Target.IsState && set.Target.Name == "cmd":
					Gui.AddCommand( string.Join( ' ', set.Parts.Select( Resolve ) ) );
					break;
				case GuiCommand.Set set:
					Gui.Set( this, set.Target, set.Value );
					break;
				// From 0x533b70: runScript gives the game "runScript" and its argument's value.
				case GuiCommand.Other { Name: "runscript" } run:
					Gui.AddCommand( "runScript " + Resolve( run.Arguments.FirstOrDefault() ) );
					break;
				// From 0x5331f0: showCursor turns the desktop's nocursor flag off or on.
				case GuiCommand.Other { Name: "showcursor" } show:
					Gui.NoCursor = !(Lexer.TryParse( Resolve( show.Arguments.FirstOrDefault() ), out float on ) && (int)on != 0);
					break;
				case GuiCommand.Transition transition:
					if ( Gui.Find( this, transition.Target, make: true ) is { } variable
						&& variable.StartTransition( transition.From, transition.To, Gui, this ) is { } ends )
					{
						transitions.Add( new Transition( variable, ends.From, ends.To, Gui.Time, Math.Max( transition.Duration, 0 ), transition.Accel, transition.Decel ) );
						if ( transition.Duration <= 0 )
							variable.MoveBetween( ends.From, ends.To, 1 );
					}
					break;
				// From 0x533290: resetTime works the window's expressions out again afterwards.
				case GuiCommand.ResetTime reset:
					var target = reset.Window is null ? this : Gui.FindWindow( reset.Window );
					target?.ResetTime( reset.Time );
					target?.EvaluateRegisters();
					break;
				case GuiCommand.Other { Name: "evalregs" }:
					EvaluateRegisters();
					break;
				// From 0x533760: an if takes the values the window's expressions had when they were last worked out, if
				// no other window's have been since (0x5448f0), so a set before it in the same script isn't seen. That is
				// why the PDA's weapon bar moves one place per click instead of running through all its ifs.
				case GuiCommand.If branch:
					if ( Gui.RegisterOwner != this )
						EvaluateRegisters();
					Run( branch.Condition.Evaluate( registerScope ??= new RegisterScope( this ) ) != 0 ? branch.Then : branch.Else );
					break;
				case GuiCommand.Other other:
					Gui.OnCommand?.Invoke( this, other );
					break;
			}
		}
	}

	// The window's worked-out values as its ifs see them: what each variable part its ifs read was, and the time.
	(GuiRef Ref, int Part)[] registerReads;
	Dictionary<(GuiRef, int), int> registerIndex;
	float[] registerValues;
	float registerTime;
	RegisterScope registerScope;
	bool? hasRegisters;

	/// <summary>Whether the window has expressions for the game to work out (in its properties or its ifs).</summary>
	bool HasRegisters => hasRegisters ??= Decl.Properties.Any( x => x.Value.IsDynamic ) || RegisterReads.Length > 0;

	(GuiRef Ref, int Part)[] RegisterReads
	{
		get
		{
			if ( registerReads is not null )
				return registerReads;
			var reads = new List<(GuiRef, int)>();
			void Collect( GuiExpression expression )
			{
				switch ( expression )
				{
					case GuiExpression.Variable x: reads.Add( (x.Ref, x.Part) ); break;
					case GuiExpression.Binary x: Collect( x.A ); Collect( x.B ); break;
					case GuiExpression.Lookup x: Collect( x.Index ); break;
					case GuiExpression.Not x: Collect( x.A ); break;
				}
			}
			void Walk( GuiCommand[] script )
			{
				foreach ( var command in script )
				{
					if ( command is not GuiCommand.If branch )
						continue;
					Collect( branch.Condition );
					Walk( branch.Then );
					Walk( branch.Else );
				}
			}
			foreach ( var script in Decl.Events.Values.Concat( Decl.NamedEvents.Values ).Concat( Decl.Timeline.Select( x => x.Script ) ) )
				Walk( script );
			registerReads = reads.Distinct().ToArray();
			registerIndex = [];
			for ( int i = 0; i < registerReads.Length; i++ )
				registerIndex[registerReads[i]] = i;
			registerValues = new float[registerReads.Length];
			return registerReads;
		}
	}

	/// <summary>Works out the window's expressions as the game does (0x5421a0), making them the GUI's current ones.</summary>
	internal void EvaluateRegisters()
	{
		Gui.RegisterOwner = this;
		registerTime = Gui.Time;
		var reads = RegisterReads;
		for ( int i = 0; i < reads.Length; i++ )
			registerValues[i] = Read( reads[i].Ref, reads[i].Part );
	}

	/// <summary>What an if reads: the values from when the window's expressions were last worked out.</summary>
	sealed class RegisterScope( GuiWindow window ) : IGuiScope
	{
		public float Time => window.registerTime;

		public float Read( GuiRef variable, int part ) =>
			window.registerIndex.TryGetValue( (variable, part), out int i ) ? window.registerValues[i] : window.Read( variable, part );
	}

	public override string ToString() => $"{Decl.Kind} {Name}";
}
