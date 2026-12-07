#pragma warning disable CS0618 // drag-and-drop / DataObject are flagged obsolete in newer Avalonia 11.3 builds
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Styling;
using System.Globalization;
using CircuitForge.Models;
using CircuitForge.Services;
using CircuitForge.Simulation;
using DoubleCollection = Avalonia.Collections.AvaloniaList<double>;
using PointCollection = Avalonia.Collections.AvaloniaList<Avalonia.Point>;
namespace CircuitForge;

public partial class MainWindow : Window
{
    private bool _isLibraryFloating;
    private double _libraryExpandedWidth = 233;
    private readonly TranslateTransform _libraryFloatTransform = new(0, 0);
    private Point? _libraryDragStartPoint;
    private Point _libraryDragOrigin;
    private readonly DispatcherTimer _timerSimTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly ProjectFileService _files = new();
    private readonly CadSimuImportService _cadImporter = new();
    private string? _currentFilePath;
    private readonly CircuitSimulator _simulator = new();
    private readonly DispatcherTimer _blinkTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _currentFlowTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private double _currentDotOffset;
    private double _acFlowPhase;
    private readonly List<CurrentFlowDotVisual> _currentFlowDots = new();

    private sealed record SimComponentVisual(Canvas Visual, int StateHash, List<Control> AllControls);
    private readonly Dictionary<Guid, SimComponentVisual> _simComponentCache = new();
    private sealed record CachedWireVisual(List<Shape> ColoredShapes, List<Control> AllControls, string ColorHex, bool Selected);
    private readonly Dictionary<Guid, CachedWireVisual> _simWireCache = new();

    private int _currentFlowTickCount;
    private bool _blinkOn = true;
    private string? _stickyShortCircuitMessage;
    private bool _voltageProbeActive;
    private TerminalRef? _probedTerminal;
    private Point _probeViewportPos;
    private Border? _voltageProbeCallout;
    private TextBlock? _voltageProbeText;
    private bool _probeMode;
    private TerminalRef? _probeA;
    private TerminalRef? _probeB;
    private readonly HashSet<Guid> _manualWireRoutes = new();
    private bool _overlayDrawing;
    private Canvas ActiveCanvas => _overlayDrawing && OverlayCanvas is not null ? OverlayCanvas : SchematicCanvas;
    private readonly List<Control> _simDynamicVisuals = new();
    private readonly List<BlinkingLampVisual> _blinkingLampVisuals = new();
    private sealed record TimerBadgeVisual(ComponentModel Timer, TextBlock Label);
    private readonly List<TimerBadgeVisual> _timerBadgeVisuals = new();
    private readonly List<Shape> _shortCircuitBlinkVisuals = new();
    private bool _shortCircuitCalloutDismissed;
    private readonly DispatcherTimer _importWarningTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly List<Control> _importWarningVisuals = new();
    private readonly List<Ellipse> _importWarningRings = new();
    private readonly DispatcherTimer _simPulseTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private double _simPulsePhase;
    private readonly List<PaletteItem> _palette = new();

    private sealed class CategoryUiState
    {
        public string CategoryKey { get; init; } = "";
        public string LocKey { get; init; } = "";
        public bool IsExpanded { get; set; }
        public string? SelectedSubcategoryKey { get; set; }
    }

    private readonly CategoryUiState[] _categoryStates =
    {
        new() { CategoryKey = "Электропитание", LocKey = "Cat_Power" },
        new() { CategoryKey = "Автоматы", LocKey = "Cat_Breakers" },
        new() { CategoryKey = "Контакторы и переключатели", LocKey = "Cat_Contactors" },
        new() { CategoryKey = "Моторы", LocKey = "Cat_Motors" },
        new() { CategoryKey = "Кнопки", LocKey = "Cat_Buttons" },
        new() { CategoryKey = "Катушки", LocKey = "Cat_Coils" }
    };

    private sealed record SubcategoryDef(string Key, string Category, string LocKey, ComponentKind IconKind);

    private static readonly SubcategoryDef[] Subcategories =
    {
        // 1. Электропитание
        new("Power_1P", "Электропитание", "Sub_Power_1P", ComponentKind.PowerPhase),
        new("Power_3P", "Электропитание", "Sub_Power_3P", ComponentKind.PowerThreePhase),
        new("Power_DC", "Электропитание", "Sub_Power_DC", ComponentKind.PowerPlus),

        // 2. Автоматы
        new("Breakers_Fuses", "Автоматы", "Sub_Breakers_Fuses", ComponentKind.Fuse),
        new("Breakers_Mcb",   "Автоматы", "Sub_Breakers_Mcb",   ComponentKind.Breaker1P),
        new("Breakers_Rcd",   "Автоматы", "Sub_Breakers_Rcd",   ComponentKind.Rcd1PN),

        // 3. Контакторы и переключатели
        new("Contacts_Aux",       "Контакторы и переключатели", "Sub_Contacts_Aux",       ComponentKind.AuxContactNC),
        new("Contacts_Timer",     "Контакторы и переключатели", "Sub_Contacts_Timer",     ComponentKind.TimerOnContactNO),
        new("Contacts_Thermal",   "Контакторы и переключатели", "Sub_Contacts_Thermal",   ComponentKind.OverloadNO),
        new("Contacts_Contactor", "Контакторы и переключатели", "Sub_Contacts_Contactor", ComponentKind.Contactor2P),

        // 4. Моторы
        new("Motors_AC", "Моторы", "Sub_Motors_AC", ComponentKind.AcMotor),
        new("Motors_DC", "Моторы", "Sub_Motors_DC", ComponentKind.DcMotor),

        // 5. Кнопки
        new("Buttons_Push",   "Кнопки", "Sub_Buttons_Push",   ComponentKind.PushButtonNO),
        new("Buttons_Switch", "Кнопки", "Sub_Buttons_Switch", ComponentKind.ToggleSwitchNO),
        new("Buttons_Limit",  "Кнопки", "Sub_Buttons_Limit",  ComponentKind.LimitSwitchNO),

        // 6. Катушки
        new("Coils_Coils",  "Катушки", "Sub_Coils_Coils",  ComponentKind.Coil),
        new("Coils_Timers", "Катушки", "Sub_Coils_Timers", ComponentKind.TimerOnDelay),
        new("Coils_Lamps",  "Катушки", "Sub_Coils_Lamps",  ComponentKind.Lamp),
        new("Coils_Sound",  "Катушки", "Sub_Coils_Sound",  ComponentKind.Bell),
    };
    private  Stack<ProjectDocument> _undoStack = new();
    private sealed class ProjectTab
    {   
        public DateTime? ImportWarningShownUtc { get; set; }
        public HashSet<(Guid ComponentId, string TerminalId)> CadImportUnconnectedTerminals { get; } = new();
        public bool IsDirty { get; set; }
        public Guid Id { get; } = Guid.NewGuid();
        public ProjectDocument Project { get; set; } = new();
        public string? FilePath { get; set; }
        public string DisplayTitle => string.IsNullOrWhiteSpace(FilePath)
            ? (string.IsNullOrWhiteSpace(Project.Name) ? "Untitled" : Project.Name)
            : System.IO.Path.GetFileNameWithoutExtension(FilePath);
        public Stack<ProjectDocument> UndoStack { get; } = new();
        public double Zoom { get; set; } = 1.0;
        public double PanX { get; set; }
        public double PanY { get; set; }
        public bool CameraInitialized { get; set; }
    }

    private readonly List<ProjectTab> _tabs = new();
    private ProjectTab? _activeTab;
    private const int MaxUndoSteps = 100;
    private bool _dragUndoSaved;
    private bool _darkTheme = true;
    private bool _isLibraryOpen = true;
    private bool _libraryDockedRight;
    private bool _isToolbarOpen = true;
    private bool _toolbarOpenBeforeSim = true;
    private bool _libraryOpenBeforeSim = true;
    private ProjectDocument _project = new();
    private ComponentModel? _selected;
    private Guid? _propBarComponentId;
    private Guid? _selectedWireId;
    private readonly HashSet<Guid> _selectedWireIds = new();
    private Guid? _hoveredInsertWireId;
    private double _zoom = 1.0;
    private readonly ScaleTransform _zoomTransform = new(1.0, 1.0);
    private readonly TranslateTransform _panTransform = new(0, 0);
    private bool _panning;
    private bool _handMode;
    private bool _spacePanning;
    private IPointer? _pointer;
    private PaletteItem? _dragInFlight;
    private bool _dragOverCanvas;
    private int _gridCount = -1;
    private Point _panLastPoint;
    private ComponentKind? _placingKind;
    private int _placingRotation;
    private bool _wireMode;
    private readonly List<(Guid ComponentId, string TerminalId)> _terminalBatchSource = new();
    private readonly List<(Guid ComponentId, string TerminalId)> _terminalBatchTarget = new();
    private Guid? _terminalBatchSourceComponent;
    private Guid? _terminalBatchTargetComponent;
    private Point? _terminalPressPosition;
    private TerminalRef? _wireStart;
    private TerminalRef? _hoverTerminal;
    private Guid? _pressedButtonId;
    private Point _cursorPosition = new(120, 120);
    private Point? _paletteMouseDownPoint;
    private PaletteItem? _paletteDragItem;
    private bool _dragging;
    private readonly HashSet<Guid> _selectedComponentIds = new();
    private List<ComponentModel> _clipboardComponents = new();
    private bool _isPlacingPaste;
    private Point _clipboardCenter;
    private bool _forceClose;
    private List<WireModel> _clipboardWires = new();
    private bool _selectingArea;
    private Point _selectionStart;
    private Point _selectionCurrent;
    private Point _dragStart;
    private readonly Dictionary<Guid, Point> _dragOrigins = new();
    private readonly Dictionary<Guid, List<Point>> _wireDragOrigins = new();
    private Guid? _movingWireId;
    private Guid? _reconnectingWireId;
    private Guid? _resizingLineId;
    private Guid? _resizingTextId;
    private double _resizingTextStartFontSize;
    private Point _resizingTextStartPt;
    private Point? _drawingShapeStart;
    private bool _lineChainActive;
    private Point? _lineChainFirstPoint;
    private int _resizingCornerIndex = -1; 
    private Guid? _resizingBoxId;
    private Point _resizingBoxAnchor;
    private double _resizingBoxStartWidth;
    private double _resizingBoxStartHeight;
    private Point _resizingStartCursor;
    private ComponentModel? _editingTextComponent;
    private Point? _libraryResizeStart;
    private double _libraryResizeStartWidth;
    private bool _resizingLineStart;
    private Guid? _activePolylineId;
    private int _resizingLineVertexIndex = -1;
    private bool _reconnectingStartEnd;
    private int _movingWireSegment;
    private GridLayer? _gridLayer;
    private Point _wireMoveStart;
    private List<Point>? _wireMoveOriginalPath;
    private bool _wireMoveUndoSaved;
    private readonly List<Point> _wireWaypoints = new();
    private bool? _wirePreviewHorizFirst;
    private bool _dragThresholdPassed;
    private bool _wireMoveThresholdPassed;
    private string _selectedWireColorKey = "Brown";
    private int _pendingAcPhases = 1;
    private int _pendingAcVoltage = 230;
    private const double GridSize = 10;


    private static readonly (string Key, string LocKey, string Hex)[] WireColors =
    {
        ("Brown", "Wire_Color_Brown", "#8B4513"),
        ("Black", "Wire_Color_Black", "#000000"),
        ("Grey", "Wire_Color_Grey", "#6B7280"),
        ("Blue", "Wire_Color_Blue", "#2563EB"),
        ("GreenYellow", "Wire_Color_GreenYellow", "#65A30D"),
        ("Red", "Wire_Color_Red", "#DC2626")
    };

    private static readonly (string LocKey, string Hex)[] LampGlowColors =
    {
        ("Glow_Yellow", "#FACC15"),
        ("Glow_Orange", "#F97316"),
        ("Glow_Red", "#EF4444"),
        ("Glow_Green", "#22C55E")
    };

    public MainWindow()
    {
        InitializeComponent();
        ComponentLibraryBorder.RenderTransform = _libraryFloatTransform;
        // Drag from any empty part of the floating panel (including the header),
        // not just from the title text. Interactive controls are filtered out in the handler.
        ComponentLibraryBorder.AddHandler(InputElement.PointerPressedEvent, LibraryHeader_PointerPressed, RoutingStrategies.Tunnel);
        ComponentLibraryBorder.AddHandler(InputElement.PointerMovedEvent, LibraryHeader_PointerMoved, RoutingStrategies.Tunnel);
        ComponentLibraryBorder.AddHandler(InputElement.PointerReleasedEvent, LibraryHeader_PointerReleased, RoutingStrategies.Tunnel);
        LocalizationService.LanguageChanged += ApplyLanguage;
        _blinkTimer.Tick += (_, _) =>
        {
            _blinkOn = !_blinkOn;
            if (_simulator.IsRunning && _project.Components.Any(c => c.Kind == ComponentKind.BlinkingLamp && _simulator.IsEnergized(c.Id)))
                UpdateBlinkingLampVisuals();

            if (_simulator.IsRunning && _simulator.HasShortCircuit)
            {
                foreach (var shape in _shortCircuitBlinkVisuals)
                    shape.Opacity = _blinkOn ? 0.95 : 0.18;
            }
        };

        Opened += (_, _) =>
        {
            FitToWorkArea();
            if (string.IsNullOrWhiteSpace(_currentFilePath))
            {
                RestoreCameraState(null);
                if (_activeTab is not null)
                {
                    _activeTab.Zoom = _zoom;
                    _activeTab.PanX = _panTransform.X;
                    _activeTab.PanY = _panTransform.Y;
                    _activeTab.CameraInitialized = true;
                }
            }
        };
        Closing += async (sender, e) =>
        {
            if (_forceClose) return;

            var dirtyTabs = _tabs.Where(t => t.IsDirty).ToList();
            if (dirtyTabs.Count > 0)
            {
                e.Cancel = true; // Приостанавливаем закрытие, чтобы показать диалог
                foreach (var tab in dirtyTabs)
                {
                    var res = await PromptSaveConfirmationAsync(tab);
                    if (res == SaveConfirmResult.Cancel)
                        return; // Пользователь нажал "Отмена" — остаёмся в программе
                    
                    // Если нажали "Не сохранять" или файл успешно сохранился — сбрасываем флаг изменений
                    tab.IsDirty = false;
                }
            }

            _forceClose = true;
            SaveCameraState();
            Close(); 
        };
        BuildPalette();
        Dispatcher.UIThread.Post(UpdateLibraryHeight);
        _currentFlowTimer.Interval = TimeSpan.FromMilliseconds(35);
        _currentFlowTimer.Tick += (_, _) =>
        {
            try
            {
                if (!_simulator.IsRunning || !_project.Wires.Any(IsCurrentFlowWire)) return;
                _currentDotOffset = (_currentDotOffset + 1.8) % 24;
                _acFlowPhase = (_acFlowPhase + 0.35) % (Math.PI * 2.0);
                if (++_currentFlowTickCount >= 25)
                {
                    _currentFlowTickCount = 0;
                    _simulator.AdvanceCurrentFlowSequence();
                }
                UpdateCurrentFlowDots();
            }
            catch (Exception ex)
            {
                StatusText.Text = L("Anim_Error", ex.Message);
            }
        };
        _timerSimTimer.Interval = TimeSpan.FromMilliseconds(30);
        _timerSimTimer.Tick += (_, _) =>
        {
            if (!_simulator.IsRunning) return;
            UpdateVoltageProbe(_probeViewportPos);
            if (_simulator.Step(_project, out var needsFullRedraw))
            {
                if (!_voltageProbeActive)
                {
                    if (_selected is not null) RefreshSelectedStatus();
                    else StatusText.Text = _simulator.Message;
                }

                if (needsFullRedraw)
                {
                    CheckAndNotifyShortCircuit();
                    Redraw();
                }
                else
                {
                    UpdateTimerBadgeVisuals();
                }
            }
        };
        _simPulseTimer.Tick += (_, _) => UpdateSimPulse();
        _importWarningTimer.Tick += (_, _) => UpdateImportWarningAnimation();
        var viewTransform = new TransformGroup();
        viewTransform.Children.Add(_zoomTransform);
        viewTransform.Children.Add(_panTransform);
        SchematicCanvas.RenderTransform = viewTransform;
        SchematicCanvas.RenderTransformOrigin = RelativePoint.TopLeft;
        OverlayCanvas.RenderTransform = viewTransform;
        OverlayCanvas.RenderTransformOrigin = RelativePoint.TopLeft;
        DragDrop.SetAllowDrop(Viewport, true);
        DragDrop.SetAllowDrop(SchematicCanvas, true);
        Viewport.AddHandler(DragDrop.DragOverEvent, Canvas_DragOver);
        Viewport.AddHandler(DragDrop.DropEvent, Canvas_Drop);
        Viewport.AddHandler(DragDrop.DragLeaveEvent, Canvas_DragLeave);
        SchematicCanvas.AddHandler(DragDrop.DragOverEvent, Canvas_DragOver);
        SchematicCanvas.AddHandler(DragDrop.DropEvent, Canvas_Drop);
        SchematicCanvas.AddHandler(DragDrop.DragLeaveEvent, Canvas_DragLeave);
        Viewport.AddHandler(InputElement.PointerWheelChangedEvent, Canvas_MouseWheel, RoutingStrategies.Tunnel);
        Viewport.AddHandler(InputElement.PointerPressedEvent, Canvas_MiddleMouseDown, RoutingStrategies.Tunnel);
        Viewport.AddHandler(InputElement.PointerMovedEvent, Canvas_MiddleMouseMove, RoutingStrategies.Tunnel);
        Viewport.AddHandler(InputElement.PointerReleasedEvent, Canvas_MiddleMouseUp, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, Window_PreviewKeyUp, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerPressedEvent, Window_GlobalPointerPressed, RoutingStrategies.Tunnel);
        NewProject();
        ApplyLanguage();
        SetTheme(true);
    }

    private void Window_GlobalPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ComponentSearchBox is not null && ComponentSearchBox.IsFocused)
        {
            var pos = e.GetPosition(ComponentSearchBox);
            var bounds = ComponentSearchBox.Bounds;
            if (pos.X < 0 || pos.Y < 0 || pos.X > bounds.Width || pos.Y > bounds.Height)
            {
                TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            }
        }
    }

    private void ToggleLibraryFloating_Click(object? sender, RoutedEventArgs e)
    {
        _isLibraryFloating = !_isLibraryFloating;
        if (!_isLibraryFloating)
        {
            if (ComponentLibraryBorder is not null && Bounds.Width > 0)
            {
                var center = ComponentLibraryBorder.TranslatePoint(
                    new Point(ComponentLibraryBorder.Bounds.Width / 2.0, 0), this);
                if (center is Point p)
                    _libraryDockedRight = p.X > Bounds.Width / 2.0;
            }
            _libraryFloatTransform.X = 0;
            _libraryFloatTransform.Y = 0;
            UpdatePanelsDock();
        }
        UpdateLibraryFloatingUi();
    }

    private void TextTool_Click(object? sender, RoutedEventArgs e) =>
        StartPlacingAnnotation(ComponentKind.TextLabel, L("Tool_Text_Default"));

    private void RectTool_Click(object? sender, RoutedEventArgs e) =>
        StartPlacingAnnotation(ComponentKind.DrawRectangle, "");

    private void CircleTool_Click(object? sender, RoutedEventArgs e) =>
        StartPlacingAnnotation(ComponentKind.DrawEllipse, "");

    private void LineTool_Click(object? sender, RoutedEventArgs e) =>
        StartPlacingAnnotation(ComponentKind.DrawLine, "");

    private void StartPlacingAnnotation(ComponentKind kind, string defaultTag)
    {
        if (_simulator.IsRunning)
        {
            StatusText.Text = L("Sim_Stop_First");
            return;
        }
        DisableHandMode();
        _wireMode = false;
        _wireStart = null;
        ClearLineChain();
        _drawingShapeStart = null;
        _placingKind = kind;
        _placingRotation = 0;
        _selected = null;
        _selectedComponentIds.Clear();
        _selectedWireId = null;
        StatusText.Text = L("Preview_Status", L(kind switch
        {
            ComponentKind.TextLabel => "Tool_Text",
            ComponentKind.DrawRectangle => "Tool_Rect",
            ComponentKind.DrawEllipse => "Tool_Circle",
            _ => "Tool_Line"
        }));
        Redraw();
    }

    private void UpdateLibraryFloatingUi()
    {
        if (PinLibraryIcon is not null)
            PinLibraryIcon.Text = _isLibraryFloating ? "❐" : "📌";
        if (PinLibraryButton is not null)
            ToolTip.SetTip(PinLibraryButton, L(_isLibraryFloating ? "Library_Dock" : "Library_Undock"));
        if (DockSideButton is not null)
            DockSideButton.IsVisible = !_isLibraryFloating;
        if (LibraryHeaderGrid is not null)
            LibraryHeaderGrid.Cursor = new Cursor(_isLibraryFloating ? StandardCursorType.SizeAll : StandardCursorType.Arrow);
        if (ComponentLibraryBorder is not null)
            ComponentLibraryBorder.Cursor = new Cursor(_isLibraryFloating ? StandardCursorType.SizeAll : StandardCursorType.Arrow);
    }

    private void ToggleLibraryDockSide_Click(object? sender, RoutedEventArgs e)
    {
        if (_isLibraryFloating) return;
        _libraryDockedRight = !_libraryDockedRight;
        _libraryDragStartPoint = null;
        _libraryFloatTransform.X = 0;
        _libraryFloatTransform.Y = 0;
        UpdatePanelsDock();
    }

    private void UpdatePanelsDock()
    {
        if (PanelsHost is not null)
        {
            PanelsHost.HorizontalAlignment = _libraryDockedRight
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Left;
            PanelsHost.Margin = _libraryDockedRight
                ? new Thickness(0, 16, 16, 16)
                : new Thickness(16, 16, 0, 16);

            // The library must stay at the outer edge, the small toolbar next to it.
            var children = PanelsHost.Children;
            children.Remove(ComponentLibraryBorder);
            children.Remove(LeftToolbarBorder);
            if (_libraryDockedRight)
            {
                children.Add(LeftToolbarBorder);
                children.Add(ComponentLibraryBorder);
            }
            else
            {
                children.Add(ComponentLibraryBorder);
                children.Add(LeftToolbarBorder);
            }
        }

        if (LibraryRootGrid is not null)
        {
            Grid.SetColumn(LibraryContentGrid, _libraryDockedRight ? 1 : 0);
            Grid.SetColumn(LibraryResizeHandle, _libraryDockedRight ? 0 : 1);
            LibraryRootGrid.ColumnDefinitions[0].Width = _libraryDockedRight
                ? new GridLength(5)
                : new GridLength(1, GridUnitType.Star);
            LibraryRootGrid.ColumnDefinitions[1].Width = _libraryDockedRight
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(5);
        }

        if (CollapsedLibraryBar is not null)
            CollapsedLibraryBar.HorizontalAlignment = _libraryDockedRight
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Left;

        UpdateLibraryToggleUi();
        UpdateLibraryHeight();
    }

    private void ToggleToolbar_Click(object? sender, RoutedEventArgs e) => SetToolbarOpen(!_isToolbarOpen);

    private void SetToolbarOpen(bool isOpen)
    {
        _isToolbarOpen = isOpen;
        if (ToolbarToolsPanel is not null)
        {
            // Animate collapse/expand; keep IsVisible true so transitions can run.
            ToolbarToolsPanel.IsVisible = true;
            ToolbarToolsPanel.Opacity = isOpen ? 1 : 0;
            ToolbarToolsPanel.MaxHeight = isOpen ? 500 : 0;
        }
        UpdateToolbarToggleUi();
    }

    private void UpdateToolbarToggleUi()
    {
        if (ToggleToolbarIcon is not null)
            ToggleToolbarIcon.Text = _isToolbarOpen ? "▲" : "▼";
        if (ToggleToolbarButton is not null)
            ToolTip.SetTip(ToggleToolbarButton, L(_isToolbarOpen ? "Toolbar_Collapse" : "Toolbar_Expand"));
    }

    private bool IsLibraryDragSource(PointerEventArgs e)
    {
        // Buttons (palette items), search field, scrollbars and the resize grip keep their own
        // interactions; every other empty area of the panel can start a float drag.
        var source = e.Source as Control;
        while (source is not null && !ReferenceEquals(source, ComponentLibraryBorder))
        {
            if (source is Button or TextBox or Avalonia.Controls.Primitives.ScrollBar ||
                ReferenceEquals(source, LibraryResizeHandle))
                return false;
            source = source.Parent as Control;
        }
        return true;
    }

    private void LibraryHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_isLibraryFloating || !IsLibraryDragSource(e) ||
            !e.GetCurrentPoint(ComponentLibraryBorder).Properties.IsLeftButtonPressed) return;
        _libraryDragStartPoint = e.GetPosition(this);
        _libraryDragOrigin = new Point(_libraryFloatTransform.X, _libraryFloatTransform.Y);
        e.Pointer.Capture(ComponentLibraryBorder);
        e.Handled = true;
    }
    private void LibraryHeader_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isLibraryFloating || _libraryDragStartPoint is null) return;
        var cur = e.GetPosition(this);
        _libraryFloatTransform.X = _libraryDragOrigin.X + (cur.X - _libraryDragStartPoint.Value.X);
        _libraryFloatTransform.Y = _libraryDragOrigin.Y + (cur.Y - _libraryDragStartPoint.Value.Y);
        e.Handled = true;
    }
    private void LibraryResize_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_isLibraryOpen || !e.GetCurrentPoint(LibraryResizeHandle).Properties.IsLeftButtonPressed) return;
        _libraryResizeStart = e.GetPosition(this);
        _libraryResizeStartWidth = ComponentLibraryBorder.Bounds.Width;
        e.Pointer.Capture(LibraryResizeHandle);
        e.Handled = true;
    }

    private void LibraryResize_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_libraryResizeStart is null) return;
        var dx = e.GetPosition(this).X - _libraryResizeStart.Value.X;
        var widthDelta = _libraryDockedRight ? -dx : dx;
        ComponentLibraryBorder.Width = Math.Clamp(_libraryResizeStartWidth + widthDelta, 150, 420);
        e.Handled = true;
    }

    private void LibraryResize_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_libraryResizeStart is null) return;
        _libraryResizeStart = null;
        if (ReferenceEquals(e.Pointer.Captured, LibraryResizeHandle))
            e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void LibraryHeader_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_libraryDragStartPoint is null) return;
        _libraryDragStartPoint = null;
        if (ReferenceEquals(e.Pointer.Captured, ComponentLibraryBorder))
            e.Pointer.Capture(null);
        e.Handled = true;
    }
    private void HandTool_Click(object? sender, RoutedEventArgs e)
    {
        _handMode = !_handMode;
        UpdateHandToolAppearance();
        Cursor = new Cursor(_handMode ? StandardCursorType.Hand : StandardCursorType.Arrow);
    }

    private void UpdateHandToolAppearance()
    {
        var active = _handMode || _spacePanning;
        if (active)
        {
            HandToolButton.Background = Brush("#2563EB");
            HandToolButton.BorderBrush = Brush("#60A5FA");
            HandToolIcon.Fill = Brushes.White;
        }
        else
        {
            HandToolButton.ClearValue(BackgroundProperty);
            HandToolButton.ClearValue(BorderBrushProperty);
            HandToolIcon.Fill = _darkTheme ? Brush("#E2E8F0") : Brush("#334155");
        }
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => ApplyZoomStep(1.15);
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => ApplyZoomStep(1.0 / 1.15);


    private void ApplyZoomStep(double factor)
    {
        var oldZoom = _zoom;
        _zoom = Math.Clamp(_zoom * factor, 0.35, 3.0);
        var ratio = _zoom / oldZoom;
        var center = new Point(Viewport.Bounds.Width / 2.0, Viewport.Bounds.Height / 2.0);

        UpdateShortCircuitCalloutPosition();
        _panTransform.X = center.X - (center.X - _panTransform.X) * ratio;
        _panTransform.Y = center.Y - (center.Y - _panTransform.Y) * ratio;
        _gridLayer?.SetZoom(_zoom);
        _zoomTransform.ScaleX = _zoom;
        _zoomTransform.ScaleY = _zoom;
        ZoomStatusText.Text = $"{Math.Round(_zoom * 100)}%";
        Redraw();
        SaveCameraState();
    }

    private void Window_PreviewKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            if (_spacePanning)
            {
                _spacePanning = false;
                UpdateHandToolAppearance();
                if (!_panning)
                    Cursor = new Cursor(_handMode ? StandardCursorType.Hand : StandardCursorType.Arrow);
            }
            e.Handled = true;
        }
    }
    private void CopySelected()
    {
        if (_selectedComponentIds.Count == 0 && _selected is not null)
            _selectedComponentIds.Add(_selected.Id);

        if (_selectedComponentIds.Count == 0) return;

        var selectedSet = _selectedComponentIds.ToHashSet();

        _clipboardComponents = _project.Components
            .Where(c => selectedSet.Contains(c.Id))
            .Select(c => new ComponentModel
            {
                Id = c.Id,
                Kind = c.Kind,
                Tag = c.Tag,
                X = c.X,
                Y = c.Y,
                CustomWidth = c.CustomWidth,
                CustomHeight = c.CustomHeight,
                FontSize = c.FontSize,
                Rotation = c.Rotation,
                LineAngle = c.LineAngle,
                LinePoints = c.LinePoints?.Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList(),
                Phases = c.Phases,
                Voltage = c.Voltage,
                DelayOnSeconds = c.DelayOnSeconds,
                DelayOffSeconds = c.DelayOffSeconds,
                EnableTon = c.EnableTon,
                EnableTof = c.EnableTof,
                GlowColorHex = c.GlowColorHex
            }).ToList();

        _clipboardWires = _project.Wires
            .Where(w => selectedSet.Contains(w.StartComponentId) && selectedSet.Contains(w.EndComponentId))
            .Select(w => new WireModel
            {
                Id = w.Id,
                StartComponentId = w.StartComponentId,
                StartTerminalId = w.StartTerminalId,
                EndComponentId = w.EndComponentId,
                EndTerminalId = w.EndTerminalId,
                ColorKey = w.ColorKey,
                Waypoints = (w.Waypoints ?? new List<WireWaypoint>())
                    .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList()
            }).ToList();

        // Вычисляем геометрический центр копируемой группы, чтобы цеплять её к курсору
        var avgX = _clipboardComponents.Average(c => c.X);
        var avgY = _clipboardComponents.Average(c => c.Y);
        _clipboardCenter = new Point(Snap(avgX), Snap(avgY));

        StatusText.Text = L("Clipboard_Copied", _clipboardComponents.Count);
    }

    private void CutSelected()
    {
        if (_simulator.IsRunning) return;
        CopySelected();
        if (_clipboardComponents.Count > 0)
        {
            var count = _clipboardComponents.Count;
            DeleteSelected();
            StatusText.Text = L("Clipboard_Cut", count);
        }
    }

    private void StartPastePlacement()
    {
        if (_simulator.IsRunning || _clipboardComponents.Count == 0) return;

        DisableHandMode();
        _selected = null;
        _selectedComponentIds.Clear();
        _selectedWireId = null;
        _placingKind = null;
        _wireMode = false;
        ClearLineChain();
        _drawingShapeStart = null;
        _isPlacingPaste = true;

        StatusText.Text = L("Clipboard_Placing");
        Redraw();
    }

    private void CommitPastedPlacement(Point clickPos)
    {
        if (!_isPlacingPaste || _clipboardComponents.Count == 0) return;

        PushUndoState();

        var targetCenter = new Point(Snap(clickPos.X), Snap(clickPos.Y));
        var deltaX = targetCenter.X - _clipboardCenter.X;
        var deltaY = targetCenter.Y - _clipboardCenter.Y;

        var idMap = new Dictionary<Guid, Guid>();
        var newSelectedIds = new HashSet<Guid>();
        ComponentModel? lastPasted = null;

        foreach (var c in _clipboardComponents)
        {
            var newId = Guid.NewGuid();
            idMap[c.Id] = newId;

            var newComp = new ComponentModel
            {
                Id = newId,
                Kind = c.Kind,
                Tag = NextTag(c.Tag),
                X = Snap(c.X + deltaX),
                Y = Snap(c.Y + deltaY),
                CustomWidth = c.CustomWidth,
                CustomHeight = c.CustomHeight,
                FontSize = c.FontSize,
                Rotation = c.Rotation,
                LineAngle = c.LineAngle,
                LinePoints = c.LinePoints?.Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList(),
                Phases = c.Phases,
                Voltage = c.Voltage,
                DelayOnSeconds = c.DelayOnSeconds,
                DelayOffSeconds = c.DelayOffSeconds,
                EnableTon = c.EnableTon,
                EnableTof = c.EnableTof,
                GlowColorHex = c.GlowColorHex
            };

            _project.Components.Add(newComp);
            newSelectedIds.Add(newId);
            lastPasted = newComp;
        }

        foreach (var w in _clipboardWires)
        {
            if (idMap.TryGetValue(w.StartComponentId, out var newStartId) &&
                idMap.TryGetValue(w.EndComponentId, out var newEndId))
            {
                var newWaypoints = (w.Waypoints ?? new List<WireWaypoint>())
                    .Select(p => new WireWaypoint { X = Snap(p.X + deltaX), Y = Snap(p.Y + deltaY) }).ToList();

                _project.Wires.Add(new WireModel
                {
                    StartComponentId = newStartId,
                    StartTerminalId = w.StartTerminalId,
                    EndComponentId = newEndId,
                    EndTerminalId = w.EndTerminalId,
                    ColorKey = w.ColorKey,
                    Waypoints = newWaypoints
                });
            }
        }

        _isPlacingPaste = false;
        _selectedComponentIds.Clear();
        foreach (var id in newSelectedIds) _selectedComponentIds.Add(id);
        _selected = lastPasted;

        RefreshSelectedStatus();
        Redraw();
        StatusText.Text = L("Clipboard_Pasted", newSelectedIds.Count);
    }

    private void LanguageRu_Click(object? sender, RoutedEventArgs e)
    {
    LocalizationService.SetLanguage(AppLanguage.Ru);
    LanguageButton.Content = "RU";
    }

    private void LanguageEn_Click(object? sender, RoutedEventArgs e)
    {
    LocalizationService.SetLanguage(AppLanguage.En);
    LanguageButton.Content = "EN";
    }

    private void LanguageEs_Click(object? sender, RoutedEventArgs e)
    {
    LocalizationService.SetLanguage(AppLanguage.Es);
    LanguageButton.Content = "ES";
    }


    private void FitToWorkArea()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var scale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
        var workW = screen.WorkingArea.Width / scale;
        var workH = screen.WorkingArea.Height / scale;
        if (Width > workW) Width = workW;
        if (Height > workH) Height = workH;
        MinWidth = Math.Min(900, Width);
        MinHeight = Math.Min(540, Height);
    }

    private void FitSchematicToViewport()
    {
        var bounds = new List<Point>();
        foreach (var component in _project.Components)
        {
            var halfW = component.CustomWidth > 0 ? component.CustomWidth / 2.0 : 65;
            var halfH = component.CustomHeight > 0 ? component.CustomHeight / 2.0 : 50;
            bounds.Add(new Point(component.X - halfW, component.Y - halfH));
            bounds.Add(new Point(component.X + halfW, component.Y + halfH));
        }
        foreach (var wire in _project.Wires)
        {
            var a = _project.Components.FirstOrDefault(c => c.Id == wire.StartComponentId);
            var b = _project.Components.FirstOrDefault(c => c.Id == wire.EndComponentId);
            if (a is null || b is null) continue;
            bounds.Add(TerminalPosition(a, wire.StartTerminalId));
            bounds.Add(TerminalPosition(b, wire.EndTerminalId));
            bounds.AddRange(wire.Waypoints.Select(p => new Point(p.X, p.Y)));
        }
        if (bounds.Count == 0) { _zoom = 1; _panTransform.X = 0; _panTransform.Y = 0; }
        else
        {
            var left = bounds.Min(p => p.X); var right = bounds.Max(p => p.X);
            var top = bounds.Min(p => p.Y); var bottom = bounds.Max(p => p.Y);
            var width = Math.Max(1, right - left); var height = Math.Max(1, bottom - top);
            const double margin = 48;
            _zoom = Math.Clamp(Math.Min((Viewport.Bounds.Width - margin * 2) / width, (Viewport.Bounds.Height - margin * 2) / height), 0.2, 3.0);
            _panTransform.X = (Viewport.Bounds.Width - width * _zoom) / 2 - left * _zoom;
            _panTransform.Y = (Viewport.Bounds.Height - height * _zoom) / 2 - top * _zoom;
        }
        _zoomTransform.ScaleX = _zoom; _zoomTransform.ScaleY = _zoom;
        SaveCameraState();
        StatusText.Text = L("Fit_Status");
    }

    private string CameraStatePath => System.IO.Path.Combine(AppContext.BaseDirectory, "camera-state.json");

    private enum SaveConfirmResult { Save, DontSave, Cancel }

    private async Task<SaveConfirmResult> PromptSaveConfirmationAsync(ProjectTab tab)
    {
        var tcs = new TaskCompletionSource<SaveConfirmResult>();

        var saveBtn = new Button { Content = L("Btn_Save"), Width = 95, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        var dontSaveBtn = new Button { Content = L("Btn_DontSave"), Width = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancelBtn = new Button { Content = L("Cancel_Action"), Width = 80, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { saveBtn, dontSaveBtn, cancelBtn }
        };

        var dialog = new Window
        {
            Title = L("Dialog_Save_Title"),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = string.Format(L("Dialog_Save_Message"), tab.DisplayTitle),
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 13
                    },
                    btnPanel
                }
            }
        };

        saveBtn.Click += async (_, _) =>
        {
            var prevTab = _activeTab;
            if (_activeTab != tab) SwitchToTab(tab);
            var saved = await SaveProjectAsync();
            if (_activeTab != prevTab && prevTab is not null) SwitchToTab(prevTab);

            tcs.TrySetResult(saved ? SaveConfirmResult.Save : SaveConfirmResult.Cancel);
            dialog.Close();
        };

        dontSaveBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(SaveConfirmResult.DontSave);
            dialog.Close();
        };

        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(SaveConfirmResult.Cancel);
            dialog.Close();
        };

        dialog.Closed += (_, _) => tcs.TrySetResult(SaveConfirmResult.Cancel);

        await dialog.ShowDialog(this);
        return await tcs.Task;
    }

    private void RestoreCameraState(string? projectPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(projectPath)) ResetCameraToGridCenter();
            else
            {
                var states = System.IO.File.Exists(CameraStatePath)
                    ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, CameraState>>(System.IO.File.ReadAllText(CameraStatePath))
                    : null;
                var key = System.IO.Path.GetFullPath(projectPath);
                if (states is null || !states.TryGetValue(key, out var state)) ResetCameraToGridCenter();
                else if (double.IsFinite(state.Zoom) && double.IsFinite(state.X) && double.IsFinite(state.Y))
                { _zoom = Math.Clamp(state.Zoom, 0.2, 3.0); _panTransform.X = state.X; _panTransform.Y = state.Y; }
            }
            _zoomTransform.ScaleX = _zoom; _zoomTransform.ScaleY = _zoom;
        }
        catch { /* Ignore an unreadable preference and use the default view. */ }
    }

    private void ResetCameraToGridCenter()
    {
        _zoom = 1;
        _panTransform.X = (Viewport.Bounds.Width - SchematicCanvas.Width) / 2;
        _panTransform.Y = (Viewport.Bounds.Height - SchematicCanvas.Height) / 2;
    }

    private void SaveCameraState()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_currentFilePath)) return;
            var states = System.IO.File.Exists(CameraStatePath)
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, CameraState>>(System.IO.File.ReadAllText(CameraStatePath)) ?? new()
                : new Dictionary<string, CameraState>();
            states[System.IO.Path.GetFullPath(_currentFilePath)] = new CameraState(_zoom, _panTransform.X, _panTransform.Y);
            System.IO.File.WriteAllText(CameraStatePath, System.Text.Json.JsonSerializer.Serialize(states));
        }
        catch { /* Camera preferences are optional. */ }
    }

    // ---- small helpers replacing WPF-only API -------------------------------------------------
    private static double Len(Point p) => Math.Sqrt(p.X * p.X + p.Y * p.Y);
    private static double Len(Vector v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);

    private static Transform ScaleAbout(double sx, double sy, double cx, double cy) =>
        new MatrixTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateScale(sx, sy) * Matrix.CreateTranslation(cx, cy));

    private static Transform RotateAbout(double degrees, double cx, double cy) =>
        new MatrixTransform(Matrix.CreateTranslation(-cx, -cy) * Matrix.CreateRotation(degrees * Math.PI / 180.0) * Matrix.CreateTranslation(cx, cy));

    private void CaptureCanvas() => _pointer?.Capture(SchematicCanvas);

    private void ReleaseCapture()
    {
        if (_pointer is not null && ReferenceEquals(_pointer.Captured, SchematicCanvas))
            _pointer.Capture(null);
    }

    private bool IsLeft(PointerEventArgs e) => e.GetCurrentPoint(Viewport).Properties.IsLeftButtonPressed;

    private async Task ShowMessageAsync(string title, string message)
    {
        var ok = new Button { Content = "OK", Width = 80, HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        var dialog = new Window
        {
            Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 14,
                Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, ok }
            }
        };
        ok.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }


    private static string SubcategoryFor(string title) => title switch
    {
        
        "Фаза" or "Нейтраль" or "Земля" or "Фаза и нейтраль" or "Фаза, нейтраль и земля" => "Power_1P",
        "Три фазы" or "Три фазы и земля" or "Три фазы и нейтраль" or "Три фазы, нейтраль и земля" => "Power_3P",
        "Плюс DC" or "Минус DC" or "Земля DC" => "Power_DC",

        // 2. Автоматы
        "Предохранитель" => "Breakers_Fuses",
        "Автомат 1P" or "Автомат 1P+N" or "Автомат 2P" or "Автомат 3P" or "Автомат 3P+N" or "Автомат Unifilar" or "Тепловое реле" => "Breakers_Mcb",
        "УЗО 1P+N" or "УЗО 3P+N" => "Breakers_Rcd",

        // 3. Контакторы и переключатели
        "Контакт NC" or "Контакт NO" or "Контакт NO+NC" or "CON contact" => "Contacts_Aux",
        "Контакт таймера вкл. NO" or "Контакт таймера вкл. NC" or "Контакт таймера выкл. NO" or "Контакт таймера выкл. NC" or "Контакт таймера вкл/выкл" => "Contacts_Timer",
        "Термореле NO (97-98)" or "Термореле NC (95-96)" or "Термореле NC+NO (95-96/97-98)" => "Contacts_Thermal",
        "Контактор 2-полюсный" or "Контактор 3-полюсный" or "Контактор 4-полюсный" => "Contacts_Contactor",

        // 4. Моторы
        "Двигатель AC 3~" or "Двигатель AC 3~ (Y/Δ)" or "Двигатель AC 1~" => "Motors_AC",
        "Двигатель DC" => "Motors_DC",

        // 5. Кнопки
        "Кнопка NO" or "Кнопка NC" or "Кнопка NO+NC" or "Кнопка CON" => "Buttons_Push",
        "Переключатель NO" or "Переключатель NC" or "Переключатель NO+NC" or "Переключатель CON" or "Crossover switch" => "Buttons_Switch",
        "Концевик NO" or "Концевик NC" => "Buttons_Limit",

        // 6. Катушки
        "Катушка" => "Coils_Coils",
        "Таймер задержки включения" or "Таймер задержки выключения" or "Таймер вкл/выкл" => "Coils_Timers",
        "Лампа" or "Лампа мигающая" => "Coils_Lamps",
        "Звонок" or "Сирена" => "Coils_Sound",

        _ => "Other"
    };



    private ContextMenu BuildWireColorMenu(Control target)
    {
        var selectedWireIdAtOpen = _selectedWireId;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        foreach (var color in WireColors)
        {
            var colorName = L(color.LocKey);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border
            {
                Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0),
                Background = Brush(color.Hex), BorderBrush = Brush("#CBD5E1"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3)
            });
            row.Children.Add(new TextBlock { Text = colorName, VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem { Header = row, ToggleType = MenuItemToggleType.CheckBox, IsChecked = _selectedWireColorKey == color.Key };
            item.Click += (_, _) =>
            {
                _selectedWireColorKey = color.Key;
                WireColorDot.Fill = Brush(WireColorHex(_selectedWireColorKey));

                if (_selectedWireIds.Count > 0 && !_simulator.IsRunning)
                {
                    var targets = _project.Wires.Where(w => _selectedWireIds.Contains(w.Id)).ToList();
                    if (targets.Any(w => !string.Equals(w.ColorKey, color.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        PushUndoState();
                        foreach (var w in targets)
                            w.ColorKey = color.Key;
                    }
                    StatusText.Text = L("Wire_Selected_Color_Changed", colorName);
                }
                else
                {
                    StatusText.Text = L("Wire_New_Color", colorName);
                }
                Redraw();
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    private ContextMenu BuildAcSourceMenu(Control target)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        menu.Items.Add(AcChoice(L("Ac_1P_230"), 1, 230));
        menu.Items.Add(AcChoice(L("Ac_1P_24"), 1, 24));
        menu.Items.Add(new Separator());
        menu.Items.Add(AcChoice(L("Ac_3P_400"), 3, 400));
        menu.Items.Add(AcChoice(L("Ac_3P_230"), 3, 230));
        return menu;
    }

    private MenuItem AcChoice(string label, int phases, int voltage)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) =>
        {
            if (_simulator.IsRunning)
            {
                StatusText.Text = L("Sim_Stop_First");
                return;
            }
            _pendingAcPhases = phases;
            _pendingAcVoltage = voltage;
            _wireMode = false;
            _wireStart = null;
            ClearLineChain();
            _drawingShapeStart = null;
            _placingKind = ComponentKind.AcSupply;
            _placingRotation = 0;
            _selected = null;
            _selectedComponentIds.Clear();
            _selectedWireId = null;
            StatusText.Text = L("Ac_Source_Status", phases, voltage);
            Redraw();
        };
        return item;
    }
    private static void AddMiniBreakerPole(Canvas canvas, double x, bool isNeutral, IBrush p)
    {
        var glyph = new Canvas
        {
            Width = 22,
            Height = 26,
            RenderTransform = ScaleAbout(0.86, 0.86, 11, 13),
            RenderTransformOrigin = RelativePoint.TopLeft
        };

        // Верхний провод и кружок
        AddLine(glyph, 13.0, 0, 13.0, 4.5, p, 1.3);
        glyph.Children.Add(new Ellipse { Width = 3.2, Height = 3.2, Stroke = p, StrokeThickness = 1.2, Fill = Brushes.Transparent });
        Canvas.SetLeft(glyph.Children[^1], 11.4); Canvas.SetTop(glyph.Children[^1], 4.5);

        // Открытый нож
        AddLine(glyph, 6.5, 4.5, 13.0, 13.5, p, 1.3);

        if (isNeutral)
        {
            AddLine(glyph, 13.0, 13.5, 13.0, 26, p, 1.3);
        }
        else
        {
            // Две камеры (тепловая и магнитная)
            AddLine(glyph, 13.0, 13.5, 13.0, 15, p, 1.3);
            glyph.Children.Add(new Rectangle { Width = 10, Height = 9, Stroke = p, StrokeThickness = 1.1, Fill = Brushes.Transparent });
            Canvas.SetLeft(glyph.Children[^1], 8); Canvas.SetTop(glyph.Children[^1], 15);
            AddLine(glyph, 8, 19.5, 18, 19.5, p, 1.0);
            AddLine(glyph, 13.0, 24, 13.0, 26, p, 1.3);
        }

        Canvas.SetLeft(glyph, x);
        canvas.Children.Add(glyph);
    }

    private void DisableHandMode()
    {
        if (!_handMode) return;
        _handMode = false;
        UpdateHandToolAppearance();
        if (!_spacePanning && !_panning)
            Cursor = new Cursor(StandardCursorType.Arrow);
    }

    private void ProbeTool_Click(object? sender, RoutedEventArgs e)
    {
        if (!_simulator.IsRunning)
        {
            StatusText.Text = "Запустите симуляцию для замера напряжения";
            return;
        }

        DisableHandMode();
        _probeMode = !_probeMode;
        _probeA = null;
        _probeB = null;
        _hoverTerminal = null;
        UpdateProbeToolAppearance();
        StatusText.Text = _probeMode ? "Щупы: выберите первую клемму (красный щуп)" : _simulator.Message;
        Redraw();
    }

    private void UpdateProbeToolAppearance()
    {
        if (ProbeToolButton is null) return;
        ProbeToolButton.Background = _probeMode ? Brush("#DBEAFE") : Brushes.Transparent;
        ProbeToolButton.BorderBrush = _probeMode ? Brush("#3B82F6") : Brushes.Transparent;
        if (ProbeToolIcon is not null)
            ProbeToolIcon.Foreground = Brush(_probeMode ? "#1D4ED8" : (_darkTheme ? "#E2E8F0" : "#334155"));
    }

    private void ResetProbeMeasurement()
    {
        _probeMode = false;
        _probeA = null;
        _probeB = null;
        UpdateProbeToolAppearance();
    }

    private bool ShouldAutoRerouteWire(WireModel wire, bool force = false)
    {
        if (force) return true;
        if (_manualWireRoutes.Contains(wire.Id)) return false;
        return wire.Waypoints.Count == 0;
    }

    private void RerouteWire(WireModel wire, bool force = false)
    {
        if (!ShouldAutoRerouteWire(wire, force)) return;
        var a = _project.Components.FirstOrDefault(c => c.Id == wire.StartComponentId);
        var b = _project.Components.FirstOrDefault(c => c.Id == wire.EndComponentId);
        if (a is null || b is null) return;

        var path = BuildWirePathAvoidingElements(
            TerminalPosition(a, wire.StartTerminalId),
            TerminalPosition(b, wire.EndTerminalId),
            wire.StartComponentId, wire.EndComponentId, wire.Id);
        wire.Waypoints = path.Skip(1).Take(Math.Max(0, path.Count - 2))
            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();
        _manualWireRoutes.Remove(wire.Id);
    }

    private void RerouteWiresForComponents(IEnumerable<Guid> componentIds, bool force = false)
    {
        var ids = componentIds as HashSet<Guid> ?? componentIds.ToHashSet();
        foreach (var wire in _project.Wires.Where(w => ids.Contains(w.StartComponentId) || ids.Contains(w.EndComponentId)))
            RerouteWire(wire, force);
    }
    private Control MiniSymbol(ComponentKind? kind, bool wire)
    {
        var isThreePhaseNeutralEarth = kind == ComponentKind.PowerThreePhaseNeutralEarth;
        var c = new Canvas
        {
            Width = kind switch
            {
                ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar => 22,
                ComponentKind.Breaker1PN or ComponentKind.Breaker2P => 33,
                ComponentKind.Breaker3P => 44,
                ComponentKind.Breaker3PN => 55,
                _ => 32
            },
            Height = isThreePhaseNeutralEarth ? 32 : 26
        };
        var p = Brush("#010101");
        if (wire)
        {
            c.Children.Add(new Line { StartPoint = new Point(2, 13), EndPoint = new Point(30, 13), Stroke = p, StrokeThickness = 2 });
            c.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = p });
            Canvas.SetLeft(c.Children[^1], 0); Canvas.SetTop(c.Children[^1], 10.5);
            c.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = p });
            Canvas.SetLeft(c.Children[^1], 27); Canvas.SetTop(c.Children[^1], 10.5);
            SetSymbolStrokeThickness(c, 1.4);
            return c;
        }

        if (kind is ComponentKind.PowerPhase or ComponentKind.PowerNeutral or ComponentKind.PowerEarth
            or ComponentKind.PowerPhaseNeutral or ComponentKind.PowerPhaseNeutralEarth
            or ComponentKind.PowerThreePhase or ComponentKind.PowerThreePhaseEarth
            or ComponentKind.PowerThreePhaseNeutral or ComponentKind.PowerThreePhaseNeutralEarth
            or ComponentKind.PowerPlus or ComponentKind.PowerMinus or ComponentKind.PowerDcEarth)
        {
            var labels = ComponentTerminals.GetPowerConductorLabels(kind.Value);
            var rowStep = kind == ComponentKind.PowerPhaseNeutral
                ? 12.5
                : isThreePhaseNeutralEarth
                    ? 6.0
                : labels.Contains("PE") && labels.Count > 1
                    ? 19.0 / (labels.Count - 1)
                : 23.0 / Math.Max(1, labels.Count - 1);
            for (var i = 0; i < labels.Count; i++)
            {
                var y = labels.Count == 1
                    ? 13.0
                    : kind == ComponentKind.PowerPhaseNeutral
                        ? 5.0 + i * rowStep
                        : isThreePhaseNeutralEarth
                            ? 3.5 + i * rowStep
                        : labels.Contains("PE")
                            ? 2.5 + i * rowStep
                        : 1.5 + i * rowStep;
                var text = new TextBlock
                {
                    Text = kind == ComponentKind.PowerDcEarth && labels[i] == "PE" ? "" : labels[i],
                    Foreground = p,
                    FontSize = (kind is ComponentKind.PowerPlus or ComponentKind.PowerMinus)
                    ? 11
                    : labels[i].Length > 2 ? 4.7 : kind == ComponentKind.PowerPhaseNeutral ? 5.72 : 5.5,
                    FontWeight = FontWeight.SemiBold
                };
                Canvas.SetLeft(text, kind == ComponentKind.PowerEarth ? 6 : 0);
                var labelOffset = kind is ComponentKind.PowerPlus or ComponentKind.PowerMinus
                    ? 8.0
                    : isThreePhaseNeutralEarth ? 3.5 : 5.0;
                Canvas.SetTop(text, y - labelOffset);
                c.Children.Add(text);
                if (labels[i] == "PE")
                {
                    // Protective-earth glyph followed by its conductor line.
                    var isDcEarthEmblem = kind == ComponentKind.PowerDcEarth;
                    var glyphCenterX = isDcEarthEmblem ? 13.5 : kind == ComponentKind.PowerEarth ? 21.0 : 15.0;
                    var halfWidth = isDcEarthEmblem ? 5.5 : 3.0;
                    var stemTop = isDcEarthEmblem ? 6.5 : 4.0;
                    var stemBottom = isDcEarthEmblem ? 1.5 : 1.0;
                    var bar1Y = y - stemBottom;
                    var bar2Y = y + 1.0;
                    var bar3Y = y + (isDcEarthEmblem ? 3.5 : 3.0);
                    var glyphThickness = isDcEarthEmblem ? 1.55 : 1.0;
                    c.Children.Add(new Line { StartPoint = new Point(glyphCenterX, y - stemTop), EndPoint = new Point(glyphCenterX, bar1Y), Stroke = p, StrokeThickness = glyphThickness });
                    c.Children.Add(new Line { StartPoint = new Point(glyphCenterX - halfWidth, bar1Y), EndPoint = new Point(glyphCenterX + halfWidth, bar1Y), Stroke = p, StrokeThickness = glyphThickness });
                    c.Children.Add(new Line { StartPoint = new Point(glyphCenterX - (isDcEarthEmblem ? 4.0 : 2.0), bar2Y), EndPoint = new Point(glyphCenterX + (isDcEarthEmblem ? 4.0 : 2.0), bar2Y), Stroke = p, StrokeThickness = glyphThickness });
                    c.Children.Add(new Line { StartPoint = new Point(glyphCenterX - (isDcEarthEmblem ? 2.25 : 1.0), bar3Y), EndPoint = new Point(glyphCenterX + (isDcEarthEmblem ? 2.25 : 1.0), bar3Y), Stroke = p, StrokeThickness = glyphThickness });
                }
                if (kind is not (ComponentKind.PowerEarth or ComponentKind.PowerDcEarth))
                    c.Children.Add(new Line { StartPoint = new Point(labels[i] == "PE" ? 19 : 10, y), EndPoint = new Point(30, y), Stroke = p, StrokeThickness = 1.4 });
            }
            if (kind is ComponentKind.PowerPhase or ComponentKind.PowerNeutral or ComponentKind.PowerEarth)
                c.RenderTransform = ScaleAbout(1.10, 1.10, 16, 13);
            SetSymbolStrokeThickness(c, 1.4);
            return c;
        }

        if (kind is ComponentKind.ConContact or ComponentKind.PushButtonCon or ComponentKind.ToggleSwitchCon)
        {
            AddLine(c, 16, 1, 16, 8, p, 1.7);
            AddLine(c, 16, 8, 10, 16, p, 1.7);
            AddLine(c, 6, 16, 6, 25, p, 1.7);
            AddLine(c, 26, 16, 26, 25, p, 1.7);
            AddLine(c, 6, 16, 10, 16, p, 1.7);
            AddLine(c, 22, 16, 26, 16, p, 1.7);
            if (kind == ComponentKind.PushButtonCon)
            {
                c.Children.Add(new Line { StartPoint = new Point(3, 12), EndPoint = new Point(13, 12), Stroke = p, StrokeThickness = 1.6, StrokeDashArray = new DoubleCollection { 1.5, 1.5 } });
                var eLabel = new TextBlock
                {
                    Text = "E",
                    Foreground = p,
                    FontSize = 8,
                    FontStyle = FontStyle.Italic,
                    Tag = "NoZoom"
                };
                Canvas.SetLeft(eLabel, 0); Canvas.SetTop(eLabel, 6); c.Children.Add(eLabel);
            }
        }
        else if (kind == ComponentKind.Bell)
        {
            AddLine(c, 13, 0, 13, 5, p, 1.5);
            AddLine(c, 13, 21, 13, 26, p, 1.5);
            AddLine(c, 13, 5, 13, 21, p, 1.5);
            c.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 13,5 A 8,8 0 0,1 13,21"),
                Stroke = p, StrokeThickness = 1.5, Fill = Brushes.Transparent
            });
            AddLine(c, 9, 13, 13, 13, p, 1.3);
            c.Children.Add(new Ellipse { Width = 4, Height = 4, Fill = p });
            Canvas.SetLeft(c.Children[^1], 6); Canvas.SetTop(c.Children[^1], 11);
        }
        else if (kind == ComponentKind.Siren)
        {
            AddLine(c, 11, 0, 11, 6, p, 1.5);
            AddLine(c, 11, 20, 11, 26, p, 1.5);
            c.Children.Add(new Rectangle { Width = 7, Height = 14, Stroke = p, StrokeThickness = 1.5, Fill = Brushes.Transparent });
            Canvas.SetLeft(c.Children[^1], 8); Canvas.SetTop(c.Children[^1], 6);
            c.Children.Add(new Polygon
            {
                Points = new PointCollection { new(15, 10), new(25, 5), new(25, 21), new(15, 16) },
                Stroke = p, StrokeThickness = 1.5, Fill = Brushes.Transparent
            });
        }
        else if (kind == ComponentKind.Fuse)
            {
                AddLine(c, 16, 1, 16, 25, p, 1.6);
                c.Children.Add(new Rectangle 
                { 
                    Width = 8, 
                    Height = 16, 
                    Stroke = p, 
                    StrokeThickness = 1.5, 
                    Fill = Brushes.Transparent 
                });
                Canvas.SetLeft(c.Children[^1], 12); 
                Canvas.SetTop(c.Children[^1], 5);
                SetSymbolStrokeThickness(c, 1.4);
                return c;
            }
        else if (kind == ComponentKind.PushButtonNO_NC)
        {
            var miniPair = new Canvas
            {
                Width = 100, Height = 64,
                RenderTransform = new ScaleTransform(0.46368, 0.46368),
                RenderTransformOrigin = RelativePoint.TopLeft,
                IsHitTestVisible = false
            };
            var miniNc = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-26, 0) };
            DrawContactSymbol(miniNc, p, true, ComponentKind.PushButtonNC, "11", "12", drawActuator: false, contactThickness: 3.67, showTerminalNumbers: false);
            miniPair.Children.Add(miniNc);
            var miniNo = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(10, 0) };
            DrawContactSymbol(miniNo, p, false, ComponentKind.PushButtonNO, "13", "14", drawActuator: false, contactThickness: 3.67, showTerminalNumbers: false);
            miniPair.Children.Add(miniNo);
            miniPair.Children.Add(new Line { StartPoint = new Point(22, 28), EndPoint = new Point(58, 28), Stroke = p, StrokeThickness = 2.16, StrokeDashArray = new DoubleCollection { 3.0, 2.2 } });
            var eLabel = new TextBlock
            {
                Text = "E",
                Foreground = p,
                FontSize = 13,
                FontStyle = FontStyle.Italic,
                Tag = "NoZoom"
            };
            Canvas.SetLeft(eLabel, 12); Canvas.SetTop(eLabel, 18); miniPair.Children.Add(eLabel);
            Canvas.SetLeft(miniPair, -3); Canvas.SetTop(miniPair, -1.96); c.Children.Add(miniPair);
        }
        else if (kind == ComponentKind.ToggleSwitchNO_NC)
        {
            var miniPair = new Canvas { Width = 100, Height = 64, RenderTransform = new ScaleTransform(0.46368, 0.46368), RenderTransformOrigin = RelativePoint.TopLeft, IsHitTestVisible = false };
            var miniNc = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-26, 0) };
            DrawContactSymbol(miniNc, p, true, ComponentKind.AuxContactNC, "1", "2", contactThickness: 3.67, showTerminalNumbers: false);
            miniPair.Children.Add(miniNc);
            var miniNo = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(10, 0) };
            DrawContactSymbol(miniNo, p, false, ComponentKind.AuxContactNO, "3", "4", contactThickness: 3.67, showTerminalNumbers: false);
            miniPair.Children.Add(miniNo);
            Canvas.SetLeft(miniPair, -3); Canvas.SetTop(miniPair, -1.96); c.Children.Add(miniPair);
        }
        else if (kind is ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC)
        {
            AddLine(c, 23, 1, 23, 8, p, 1.7);
            AddLine(c, 23, 16, 23, 25, p, 1.7);
            if (kind == ComponentKind.ToggleSwitchNC)
            {
                AddLine(c, 23, 8, 25.5, 8, p, 1.7);
                AddLine(c, 25.5, 8, 24.2, 11, p, 1.7);
                AddLine(c, 24.2, 11, 23, 16, p, 1.7);
            }
            else
            {
                AddLine(c, 18, 8, 23, 16, p, 1.7);
            }
            c.Children.Add(new Line { StartPoint = new Point(9, 12), EndPoint = new Point(20, 12), Stroke = p, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 1.5, 1.5 } });
            c.Children.Add(new Polyline
            {
                Points = new PointCollection { new(9, 9), new(7, 9), new(7, 15), new(5, 15) },
                Stroke = p, StrokeThickness = 1.3
            });
        }
        else if (kind == ComponentKind.CrossoverSwitch)
        {
            foreach (var y in new[] { 7.0, 19.0 })
            {
                AddLine(c, 1, y, 8, y, p, 1.6);
                AddLine(c, 24, y, 31, y, p, 1.6);
            }
            AddLine(c, 8, 7, 24, 19, p, 1.6);
            AddLine(c, 8, 19, 24, 7, p, 1.6);
            AddLine(c, 16, 2, 16, 7, p, 1.6);
        }
        else if (kind == ComponentKind.ThermalRelayAuxNO_NC)
        {
            var miniRelayPair = new Canvas { Width = 100, Height = 64, RenderTransform = new ScaleTransform(0.46368, 0.46368), RenderTransformOrigin = RelativePoint.TopLeft, IsHitTestVisible = false };
            var miniNcRelay = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-26, 0) };
            DrawContactSymbol(miniNcRelay, p, true, ComponentKind.AuxContactNC, "95", "96", showTerminalNumbers: false);
            miniRelayPair.Children.Add(miniNcRelay);
            var miniNoRelay = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(10, 0) };
            DrawContactSymbol(miniNoRelay, p, false, ComponentKind.AuxContactNO, "97", "98", showTerminalNumbers: false);
            miniRelayPair.Children.Add(miniNoRelay);
            DrawThermalRelayPairMark(miniRelayPair, p, 0);
            Canvas.SetLeft(miniRelayPair, -6); Canvas.SetTop(miniRelayPair, -1.96); c.Children.Add(miniRelayPair);
        }
        else if (kind is ComponentKind.OverloadNO or ComponentKind.ThermalRelayAuxNC)
        {
            AddLine(c, 23, 1, 23, 8, p, 1.7);
            AddLine(c, 23, 16, 23, 25, p, 1.7);
            if (kind == ComponentKind.ThermalRelayAuxNC)
            {
                AddLine(c, 23, 8, 25.5, 8, p, 1.7);
                AddLine(c, 25.5, 8, 24.2, 11, p, 1.7);
                AddLine(c, 24.2, 11, 23, 16, p, 1.7);
            }
            else AddLine(c, 18, 8, 23, 16, p, 1.7);
            AddLine(c, 9.5, 8, 9.5, 13, p, 1.7);
            AddLine(c, 9.5, 8, 14, 8, p, 1.7);
            AddLine(c, 14, 8, 14, 13, p, 1.7);
            c.Children.Add(new Line { StartPoint = new Point(14, 10.5), EndPoint = new Point(19.5, 10.5), Stroke = p, StrokeThickness = 1.6, StrokeDashArray = new DoubleCollection { 1.5, 1.5 } });
            c.Children.Add(new Rectangle { Width = 6, Height = 6, Stroke = p, StrokeThickness = 1.7, Fill = Brushes.Transparent });
            Canvas.SetLeft(c.Children[^1], 26); Canvas.SetTop(c.Children[^1], 8);
        }
        else if (kind is ComponentKind.TimerOnContactNO or ComponentKind.TimerOnContactNC
            or ComponentKind.TimerOffContactNO or ComponentKind.TimerOffContactNC)
        {
            var isNc = kind is ComponentKind.TimerOnContactNC or ComponentKind.TimerOffContactNC;
            var isOff = kind is ComponentKind.TimerOffContactNO or ComponentKind.TimerOffContactNC;
            AddLine(c, 16, 1, 16, 8, p, 1.7);
            AddLine(c, 16, 16, 16, 25, p, 1.7);
            if (isNc)
            {
                AddLine(c, 16, 8, 19, 8, p, 1.7);
                AddLine(c, 19, 8, 16, 16, p, 1.7);
            }
            else
            {
                AddLine(c, 11, 8, 16, 16, p, 1.7);
            }
            if (!isOff)
            {
                AddLine(c, 7, 11, 13, 11, p, 1.2);
                AddLine(c, 7, 13, 13, 13, p, 1.2);
                c.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 8,8 Q 4,12 8,16"), Stroke = p, StrokeThickness = 1.4, Fill = Brushes.Transparent });
            }
            else
            {
                AddLine(c, 18, 11, 24, 11, p, 1.2);
                AddLine(c, 18, 13, 24, 13, p, 1.2);
                c.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 23,8 Q 27,12 23,16"), Stroke = p, StrokeThickness = 1.4, Fill = Brushes.Transparent });
            }
        }
        else if (kind == ComponentKind.TimerOnOffContactNO_NC)
        {
            AddLine(c, 12, 2, 12, 9, p, 1.5);
            AddLine(c, 12, 9, 15, 9, p, 1.5);
            AddLine(c, 15, 9, 12, 17, p, 1.5);
            AddLine(c, 12, 17, 12, 24, p, 1.5);
            AddLine(c, 24, 2, 24, 9, p, 1.5);
            AddLine(c, 20, 9, 24, 17, p, 1.5);
            AddLine(c, 24, 17, 24, 24, p, 1.5);
            AddLine(c, 6, 12, 12, 12, p, 1.2);
            AddLine(c, 6, 14, 12, 14, p, 1.2);
            c.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 5,9 Q 8,13 5,17 M 8,9 Q 5,13 8,17"), Stroke = p, StrokeThickness = 1.3, Fill = Brushes.Transparent });
            c.Children.Add(new Line { StartPoint = new Point(14, 13), EndPoint = new Point(22, 13), Stroke = p, StrokeThickness = 1.1, StrokeDashArray = new DoubleCollection { 1.5, 1.5 } });
        }
        
        else if (kind is ComponentKind.PushButtonNO or ComponentKind.PushButtonNC
            or ComponentKind.LimitSwitchNO or ComponentKind.LimitSwitchNC // <--- поддержка концевиков
            or ComponentKind.AuxContactNO or ComponentKind.AuxContactNC
            or ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC)
        {
            var isButton = kind is ComponentKind.PushButtonNO or ComponentKind.PushButtonNC;
            var isLimitSwitch = kind is ComponentKind.LimitSwitchNO or ComponentKind.LimitSwitchNC;
            var isNormallyClosed = kind is ComponentKind.PushButtonNC or ComponentKind.AuxContactNC or ComponentKind.ToggleSwitchNC or ComponentKind.LimitSwitchNC;

            // Верхний неподвижный контакт
            c.Children.Add(new Line { StartPoint = new Point(23, 1), EndPoint = new Point(23, 8), Stroke = p, StrokeThickness = 1.7 });

            // Нижний вывод
            c.Children.Add(new Line { StartPoint = new Point(23, 16), EndPoint = new Point(23, 25), Stroke = p, StrokeThickness = 1.7 });

            if (isNormallyClosed)
            {
                c.Children.Add(new Line { StartPoint = new Point(23, 8), EndPoint = new Point(25.5, 8), Stroke = p, StrokeThickness = 1.7 });
                c.Children.Add(new Line { StartPoint = new Point(25.5, 8), EndPoint = new Point(24.2, 11), Stroke = p, StrokeThickness = 1.7 });
                c.Children.Add(new Line { StartPoint = new Point(24.2, 11), EndPoint = new Point(23, 16), Stroke = p, StrokeThickness = 1.7 });
            }
            else
            {
                c.Children.Add(new Line { StartPoint = new Point(18, 8), EndPoint = new Point(23, 16), Stroke = p, StrokeThickness = 1.7 });
            }

            // Обозначение обычной кнопки (буква E)
            if (isButton)
            {
                c.Children.Add(new Line { StartPoint = new Point(8, 11), EndPoint = new Point(20, 11), Stroke = p, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 1.5, 1.5 } });
                var eLabel = new TextBlock
                {
                    Text = "E",
                    Foreground = p,
                    FontSize = 8,
                    FontStyle = FontStyle.Italic,
                    Tag = "NoZoom"
                };
                Canvas.SetLeft(eLabel, 3);
                Canvas.SetTop(eLabel, 6);
                c.Children.Add(eLabel);
            }

            // Обозначение концевика (кружок-ролик со штоком)
            if (isLimitSwitch)
            {
                c.Children.Add(new Line { StartPoint = new Point(11, 11), EndPoint = new Point(20, 11), Stroke = p, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 1.5, 1.5 } });
                c.Children.Add(new Ellipse { Width = 6, Height = 6, Stroke = p, StrokeThickness = 1.3, Fill = Brushes.Transparent });
                Canvas.SetLeft(c.Children[^1], 5);
                Canvas.SetTop(c.Children[^1], 8);
            }
        }
        else if (kind == ComponentKind.AuxContactNO_NC)
        {
            AddLine(c, 10, 3, 10, 10, p, 1.6);
            AddLine(c, 10, 16, 10, 24, p, 1.6);
            AddLine(c, 10, 10, 13, 10, p, 1.6);
            AddLine(c, 13, 10, 12, 13, p, 1.6);
            AddLine(c, 12, 13, 10, 16, p, 1.6);
            AddLine(c, 22, 3, 22, 10, p, 1.6);
            AddLine(c, 19, 10, 22, 16, p, 1.6);
            AddLine(c, 22, 16, 22, 24, p, 1.6);
        }
        else if (kind == ComponentKind.OverloadNC)
        {
            c.Children.Add(new Line { StartPoint = new Point(1, 14), EndPoint = new Point(9, 14), Stroke = p, StrokeThickness = 2 });
            c.Children.Add(new Line { StartPoint = new Point(9, 7), EndPoint = new Point(9, 21), Stroke = p, StrokeThickness = 2 });
            c.Children.Add(new Line { StartPoint = new Point(21, 7), EndPoint = new Point(21, 21), Stroke = p, StrokeThickness = 2 });
            c.Children.Add(new Line { StartPoint = new Point(21, 14), EndPoint = new Point(31, 14), Stroke = p, StrokeThickness = 2 });
            c.Children.Add(new Line { StartPoint = new Point(9, 7), EndPoint = new Point(21, 7), Stroke = p, StrokeThickness = 2 });
        }
        else if (kind == ComponentKind.DcMotor)
        {
            c.Children.Add(new Ellipse { Width = 27, Height = 27, Stroke = p, StrokeThickness = 1.5 });
            Canvas.SetLeft(c.Children[^1], 5); Canvas.SetTop(c.Children[^1], 2);
            c.Children.Add(new TextBlock { Text = "M", Foreground = p, FontSize = 10, FontWeight = FontWeight.SemiBold });
            Canvas.SetLeft(c.Children[^1], 13.5); Canvas.SetTop(c.Children[^1], 4);
            AddLine(c, 12, 18, 25, 18, p, 1.8);
            c.Children.Add(new Line { StartPoint = new Point(12, 21), EndPoint = new Point(25, 21), Stroke = p, StrokeThickness = 1.4, StrokeDashArray = new DoubleCollection { 2, 1.5 } });
        }
        else if (kind == ComponentKind.AcMotorStarDelta)
        {
            // 3 вывода сверху и 3 вывода снизу
            AddLine(c, 10, 0, 12, 5, p, 1.4);
            AddLine(c, 18, 0, 18, 4, p, 1.4);
            AddLine(c, 26, 0, 24, 5, p, 1.4);
            AddLine(c, 10, 26, 12, 21, p, 1.4);
            AddLine(c, 18, 26, 18, 22, p, 1.4);
            AddLine(c, 26, 26, 24, 21, p, 1.4);

            c.Children.Add(new Ellipse { Width = 18, Height = 18, Stroke = p, StrokeThickness = 1.5 });
            Canvas.SetLeft(c.Children[^1], 9); Canvas.SetTop(c.Children[^1], 4);
            c.Children.Add(new TextBlock { Text = "M", Foreground = p, FontSize = 9, FontWeight = FontWeight.SemiBold });
            Canvas.SetLeft(c.Children[^1], 14); Canvas.SetTop(c.Children[^1], 5.5);
            c.Children.Add(new TextBlock { Text = "3", Foreground = p, FontSize = 5.5, FontWeight = FontWeight.Bold });
            Canvas.SetLeft(c.Children[^1], 12); Canvas.SetTop(c.Children[^1], 13.5);
            var wave = Geometry.Parse("M 15,17.5 C 17,15.5 20,19.5 23,17.5");
            c.Children.Add(new Avalonia.Controls.Shapes.Path { Data = wave, Stroke = p, StrokeThickness = 1.4, Fill = Brushes.Transparent });
        }
        else if (kind is ComponentKind.AcMotor or ComponentKind.AcMotor1P)
        {
            c.Children.Add(new Ellipse { Width = 27, Height = 27, Stroke = p, StrokeThickness = 1.5 });
            Canvas.SetLeft(c.Children[^1], 5); Canvas.SetTop(c.Children[^1], 2);
            c.Children.Add(new TextBlock { Text = "M", Foreground = p, FontSize = 10, FontWeight = FontWeight.SemiBold });
            Canvas.SetLeft(c.Children[^1], 13.5); Canvas.SetTop(c.Children[^1], 4);
            c.Children.Add(new TextBlock { Text = kind == ComponentKind.AcMotor ? "3" : "1", Foreground = p, FontSize = 6, FontWeight = FontWeight.Bold });
            Canvas.SetLeft(c.Children[^1], 8); Canvas.SetTop(c.Children[^1], 13);
            var wave = Geometry.Parse("M 12,18 C 16,15 20,21 26,18");
            c.Children.Add(new Avalonia.Controls.Shapes.Path { Data = wave, Stroke = p, StrokeThickness = 1.6, Fill = Brushes.Transparent });
        }
       else if (kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay)
        {
            AddLine(c, 16, 0, 16, 5, p, 1.5);
            c.Children.Add(new Rectangle { Width = 26, Height = 14, Stroke = p, StrokeThickness = 1.5 });
            Canvas.SetLeft(c.Children[^1], 3); Canvas.SetTop(c.Children[^1], 5);
            if (kind == ComponentKind.TimerOnDelay)
            {
                AddLine(c, 11, 5, 11, 19, p, 1.5);
                AddLine(c, 3, 5, 11, 19, p, 1.4);
                AddLine(c, 11, 5, 3, 19, p, 1.4);
            }
            else if (kind == ComponentKind.TimerOffDelay)
            {
                c.Children.Add(new Rectangle { Width = 8, Height = 14, Fill = p, Stroke = p, StrokeThickness = 1.4 });
                Canvas.SetLeft(c.Children[^1], 3); Canvas.SetTop(c.Children[^1], 5);
            }
            else
            {
                c.Children.Add(new Rectangle { Width = 4, Height = 14, Fill = p, Stroke = p, StrokeThickness = 1.4 });
                Canvas.SetLeft(c.Children[^1], 3); Canvas.SetTop(c.Children[^1], 5);
                AddLine(c, 14, 5, 14, 19, p, 1.5);
                AddLine(c, 7, 5, 14, 19, p, 1.4);
                AddLine(c, 14, 5, 7, 19, p, 1.4);
            }
            AddLine(c, 16, 19, 16, 25, p, 1.5);
            SetSymbolStrokeThickness(c, 1.4);
            return c;
        }
        else if (kind is ComponentKind.Coil or ComponentKind.AcSupply or ComponentKind.Lamp or ComponentKind.BlinkingLamp or ComponentKind.Motor)
        {
            if (kind == ComponentKind.Coil)
            {
                AddLine(c, 16, 0, 16, 5, p, 1.7);
                c.Children.Add(new Rectangle { Width = 22, Height = 14, Stroke = p, StrokeThickness = 1.7 });
                Canvas.SetLeft(c.Children[^1], 5); Canvas.SetTop(c.Children[^1], 5);
                AddLine(c, 25, 6, 7, 18, p, 1.4);
                AddLine(c, 16, 19, 16, 25, p, 1.7);
                SetSymbolStrokeThickness(c, 1.4);
                return c;
            }
            c.Children.Add(new Ellipse { Width = 22, Height = 22, Stroke = p, StrokeThickness = 2 });
            Canvas.SetLeft(c.Children[^1], 5); Canvas.SetTop(c.Children[^1], 2);
            if (kind is ComponentKind.Lamp or ComponentKind.BlinkingLamp)
            {
                AddLine(c, 11, 8, 21, 18, p, 2);
                AddLine(c, 21, 8, 11, 18, p, 2);
                AddLine(c, 16, 0, 16, 2, p, 1.4);
                AddLine(c, 16, 24, 16, 26, p, 1.4);
            }
            else
            {
                c.Children.Add(new TextBlock { Text = kind == ComponentKind.AcSupply ? "~" : kind == ComponentKind.Motor ? "M" : "K", Foreground = p, FontSize = 13 });
                Canvas.SetLeft(c.Children[^1], 11); Canvas.SetTop(c.Children[^1], 4);
            }
        }
        else if (kind is ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN
            or ComponentKind.Breaker2P or ComponentKind.Breaker3P or ComponentKind.Breaker3PN)
        {
            var poles = kind switch
            {
                ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar => new[] { false },
                ComponentKind.Breaker1PN => new[] { false, true },
                ComponentKind.Breaker2P => new[] { false, false },
                ComponentKind.Breaker3P => new[] { false, false, false },
                ComponentKind.Breaker3PN => new[] { false, false, false, true },
                _ => Array.Empty<bool>()
            };

            const double spacing = 11.0;
            for (var i = 0; i < poles.Length; i++)
            {
                AddMiniBreakerPole(c, i * spacing, poles[i], p);
            }
        }
        else if (kind is ComponentKind.Rcd1PN or ComponentKind.Rcd3PN)
        {
            AddLine(c, 16, 0, 16, 4, p, 1.4);     
            AddLine(c, 10, 8, 16, 12, p, 1.4);    
            AddLine(c, 16, 12, 16, 15, p, 1.4);
            c.Children.Add(new Polygon
            {
                Points = new PointCollection { new(8, 8), new(10, 6), new(12, 8), new(10, 10) },
                Fill = p, Stroke = p, StrokeThickness = 1.4
            });
            c.Children.Add(new Rectangle { Width = 22, Height = 7, Stroke = p, StrokeThickness = 1.4 });
            Canvas.SetLeft(c.Children[^1], 5); Canvas.SetTop(c.Children[^1], 15);
            AddLine(c, 16, 22, 16, 26, p, 1.4);
        }
        else if (kind == ComponentKind.ThermalRelay)
        {
            c.Children.Add(new Rectangle { Width = 28, Height = 12, Stroke = p, StrokeThickness = 1.4 });
            Canvas.SetLeft(c.Children[^1], 2); Canvas.SetTop(c.Children[^1], 6);
            AddLine(c, 16, 0, 16, 6, p, 1.4);
            AddLine(c, 16, 18, 16, 26, p, 1.4);
            c.Children.Add(new Polyline
            {
                Points = new PointCollection { new(16, 6), new(16, 9), new(23, 9), new(23, 15), new(16, 15), new(16, 18) },
                Stroke = p, StrokeThickness = 1.7
            });
        }
        else if (kind is ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P)
        {
            var poles = kind == ComponentKind.Contactor2P ? 2 : kind == ComponentKind.Contactor3P ? 3 : 4;
            var spacing = poles == 2 ? 12.0 : poles == 3 ? 9.0 : 7.0;
            var firstX = 16 - spacing * (poles - 1) / 2;
            for (var pole = 0; pole < poles; pole++)
            {
                var x = firstX + spacing * pole;
                AddLine(c, x, 2, x, 8, p, 1.5);
                AddLine(c, x - 3.5, 8, x, 15, p, 1.5);
                AddLine(c, x, 15, x, 24, p, 1.5);
            }
        }
        else if (kind is ComponentKind.CircuitBreaker or ComponentKind.DifferentialBreaker)
        {
            c.Children.Add(new Rectangle { Width = 17, Height = 21, Stroke = p, StrokeThickness = 2 });
            Canvas.SetLeft(c.Children[^1], 8); Canvas.SetTop(c.Children[^1], 2);
            if (kind == ComponentKind.DifferentialBreaker)
            {
                c.Children.Add(new TextBlock { Text = "Δ", Foreground = p, FontSize = 12 });
                Canvas.SetLeft(c.Children[^1], 11); Canvas.SetTop(c.Children[^1], 4);
            }
        }
        else
        {
            c.Children.Add(new Line { StartPoint = new Point(10, 2), EndPoint = new Point(10, 24), Stroke = p, StrokeThickness = 3 });
            c.Children.Add(new Line { StartPoint = new Point(22, 6), EndPoint = new Point(22, 20), Stroke = p, StrokeThickness = 2 });
        }
        SetSymbolStrokeThickness(c, 1.4);
        return c;
    }

    private static void SetSymbolStrokeThickness(Panel panel, double thickness)
    {
        foreach (var child in panel.Children)
        {
            if (child is Shape shape)
                shape.StrokeThickness = thickness;
            else if (child is Panel nestedPanel)
                SetSymbolStrokeThickness(nestedPanel, thickness);
        }
    }

    private static void SetSymbolStrokeThicknessForDisplay(Panel panel, double thickness, double parentScale = 1)
    {
        var localScale = 1.0;
        if (panel.RenderTransform is Transform transform)
        {
            var matrix = transform.Value;
            var scaleX = Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12);
            var scaleY = Math.Sqrt(matrix.M21 * matrix.M21 + matrix.M22 * matrix.M22);
            localScale = Math.Max(0.001, (scaleX + scaleY) / 2);
        }

        var displayScale = parentScale * localScale;
        foreach (var child in panel.Children)
        {
            if (child is Shape shape)
                shape.StrokeThickness = thickness / displayScale;
            else if (child is Panel nestedPanel)
                SetSymbolStrokeThicknessForDisplay(nestedPanel, thickness, displayScale);
        }
    }

    private static void AddMiniTogglePole(Canvas canvas, IBrush stroke, double centerX, bool closed, double terminalHalfSpan)
    {
        const double contactY = 14;
        var contactOffset = terminalHalfSpan / 2;
        var leftTerminal = centerX - terminalHalfSpan;
        var rightTerminal = centerX + terminalHalfSpan;
        var leftContact = centerX - contactOffset;
        var rightContact = centerX + contactOffset;
        AddLine(canvas, leftTerminal, contactY, leftContact - 1.5, contactY, stroke, 1.4);
        AddLine(canvas, rightContact + 1.5, contactY, rightTerminal, contactY, stroke, 1.4);
        foreach (var x in new[] { leftContact, rightContact })
        {
            canvas.Children.Add(new Ellipse { Width = 3, Height = 3, Stroke = stroke, StrokeThickness = 1.2, Fill = Brushes.Transparent });
            Canvas.SetLeft(canvas.Children[^1], x - 1.5);
            Canvas.SetTop(canvas.Children[^1], contactY - 1.5);
        }
        var bridgeY = closed ? 15.5 : 7.0;
        AddLine(canvas, leftContact, bridgeY, rightContact, bridgeY, stroke, 1.4);
        AddLine(canvas, centerX, 1, centerX, bridgeY, stroke, 1.4);
    }

    private static readonly Dictionary<string, IBrush> _brushCache = new();
    private static IBrush Brush(string hex)
    {
        if (!_brushCache.TryGetValue(hex, out var brush))
            _brushCache[hex] = brush = SolidColorBrush.Parse(hex);
        return brush;
    }
    private string CurrentWireColorLabel()
    {
        var locKey = WireColors.FirstOrDefault(c => c.Key == _selectedWireColorKey).LocKey;
        return string.IsNullOrEmpty(locKey) ? _selectedWireColorKey : L(locKey);
    }
    private string WireColorHex(string key) => WireColors.FirstOrDefault(c => c.Key == key).Hex ?? "#8B4513";

    private void SetPanelsForSimulation(bool running)
    {
        if (running)
        {
            _toolbarOpenBeforeSim = _isToolbarOpen;
            _libraryOpenBeforeSim = _isLibraryOpen;
            SetLibraryOpen(false);
            SetToolbarOpen(false);
        }
        else
        {
            if (_isLibraryOpen != _libraryOpenBeforeSim)
                SetLibraryOpen(_libraryOpenBeforeSim);
            if (_isToolbarOpen != _toolbarOpenBeforeSim)
                SetToolbarOpen(_toolbarOpenBeforeSim);
        }
    }

    private void StopSimulationInternal()
    {
        _stickyShortCircuitMessage = null;
        _shortCircuitCalloutDismissed = false;
        ResetVoltageProbe();
        ResetProbeMeasurement();
        if (ShortCircuitCallout is not null) ShortCircuitCallout.IsVisible = false;
        if (!_simulator.IsRunning) return;
        if (_pressedButtonId is Guid id) _simulator.SetButtonsByTag(id, false, _project);
        _pressedButtonId = null;
        ReleaseCapture();
        _simulator.Stop();
        _blinkTimer.Stop();
        _blinkOn = true;
        _currentFlowTimer.Stop();
        _timerSimTimer.Stop();
        _currentDotOffset = 0;
        _acFlowPhase = 0;
        _currentFlowTickCount = 0;
        UpdateSimulationButtons();
        SetPanelsForSimulation(false);
    }

    private void SaveCurrentTabState()
    {
        if (_activeTab is null) return;
        _activeTab.Project = _project;
        _activeTab.FilePath = _currentFilePath;
        _activeTab.Zoom = _zoom;
        _activeTab.PanX = _panTransform.X;
        _activeTab.PanY = _panTransform.Y;
        _activeTab.CameraInitialized = true;
    }

    private void SwitchToTab(ProjectTab tab)
    {
        if (_activeTab == tab) return;
        StopSimulationInternal();
        SaveCurrentTabState();

        _selectedWireIds.Clear();
        _selected = null; _selectedComponentIds.Clear(); _selectedWireId = null;
        _wireStart = null; _wireWaypoints.Clear(); _hoverTerminal = null;
        ClearLineChain();
        _drawingShapeStart = null;
        _placingKind = null; _wireMode = false; _dragging = false; _selectingArea = false;
        _dragOrigins.Clear(); _wireDragOrigins.Clear(); _pressedButtonId = null;
        ClearTerminalBatch();
        ReleaseCapture();

        _activeTab = tab;
        _project = tab.Project;
        _currentFilePath = tab.FilePath;
        _undoStack = tab.UndoStack;
        _dragUndoSaved = false;

        if (tab.CameraInitialized)
        {
            _zoom = tab.Zoom;
            _panTransform.X = tab.PanX;
            _panTransform.Y = tab.PanY;
            _zoomTransform.ScaleX = _zoom;
            _zoomTransform.ScaleY = _zoom;
        }
        else
        {
            RestoreCameraState(tab.FilePath);
            tab.Zoom = _zoom;
            tab.PanX = _panTransform.X;
            tab.PanY = _panTransform.Y;
            tab.CameraInitialized = true;
        }

        UpdateSimulationButtons();
        RebuildTabs();
        if (tab.ImportWarningShownUtc is DateTime startedAt &&
            tab.CadImportUnconnectedTerminals.Count > 0 &&
            (DateTime.UtcNow - startedAt).TotalSeconds < 6.2)
        {
            _importWarningTimer.Start();
        }
        else
        {
            _importWarningTimer.Stop();
        }
        Redraw();
    }

    private async void CloseTab(ProjectTab tab)
    {
        if (tab.IsDirty)
        {
            var answer = await PromptSaveConfirmationAsync(tab);
            if (answer == SaveConfirmResult.Cancel) return;
        }

        var idx = _tabs.IndexOf(tab);
        if (idx < 0) return;

        if (_activeTab == tab)
        {
            StopSimulationInternal();
            SaveCameraState();
        }

        _tabs.RemoveAt(idx);

        if (_tabs.Count == 0)
        {
            _activeTab = null;
            NewProject();
            return;
        }

        if (_activeTab == tab)
        {
            _activeTab = null;
            var next = _tabs[Math.Clamp(idx, 0, _tabs.Count - 1)];
            SwitchToTab(next);
            return;
        }

        RebuildTabs();
    }
    private void RebuildTabs()
    {
        if (TabsPanel is null) return;
        TabsPanel.Children.Clear();

        // Проверяем условие: открыт только один файл и он еще без имени (Untitled)
        bool hideCloseOnSingle = false;
        if (_tabs.Count == 1)
        {
            var single = _tabs[0];
            bool isUntitled = string.IsNullOrWhiteSpace(single.FilePath) &&
                              (string.IsNullOrWhiteSpace(single.Project.Name) || single.Project.Name.Equals("Untitled", StringComparison.OrdinalIgnoreCase));
            if (isUntitled)
            {
                hideCloseOnSingle = true;
            }
        }

        foreach (var tab in _tabs)
        {
            
            var isActive = tab == _activeTab;
            var showCloseButton = !hideCloseOnSingle; // Во всех других случаях крестик отображается

            var bg = isActive
                ? (_darkTheme ? Brush("#2E3440") : Brush("#FFFFFF"))
                : (_darkTheme ? Brush("#252932") : Brush("#EDF2F7"));
            var border = isActive
                ? (_darkTheme ? Brush("#3B82F6") : Brush("#2563EB"))
                : (_darkTheme ? Brush("#353B48") : Brush("#CBD5E1"));
            var fg = isActive
                ? (_darkTheme ? Brush("#F8FAFC") : Brush("#1E40AF"))
                : (_darkTheme ? Brush("#CBD5E1") : Brush("#64748B"));

            var card = new Border
            {
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1, 1, 1, isActive ? 2 : 1),
                CornerRadius = new CornerRadius(5, 5, 0, 0), // Закруглены только верхние углы
                Padding = new Thickness(10, 4, showCloseButton ? 5 : 10, 4),
                Height = 28,
                Cursor = new Cursor(StandardCursorType.Hand)
            };

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 6
            };

            var titleText = new TextBlock
            {
                Text = tab.DisplayTitle + (tab.IsDirty ? " •" : ""),
                Foreground = fg,
                FontSize = 12,
                FontWeight = isActive ? FontWeight.SemiBold : FontWeight.Normal,
                MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(titleText, string.IsNullOrWhiteSpace(tab.FilePath) ? tab.DisplayTitle : tab.FilePath);
            row.Children.Add(titleText);

            if (showCloseButton)
            {
                var closeBtn = new Button
                {
                    Content = "×",
                    Width = 16,
                    Height = 16,
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    Foreground = fg,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(3),
                    FontSize = 12,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Cursor = new Cursor(StandardCursorType.Hand)
                };

                var capturedTab = tab;
                closeBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    CloseTab(capturedTab);
                };

                row.Children.Add(closeBtn);
            }

            var clickedTab = tab;
            card.PointerPressed += (_, ev) =>
            {
                if (!ev.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                SwitchToTab(clickedTab);
                ev.Handled = true;
            };

            card.Child = row;
            TabsPanel.Children.Add(card);
        }
    }

    private void ToggleLibrary_Click(object? sender, RoutedEventArgs e)
    {
        SetLibraryOpen(!_isLibraryOpen);
    }

    private void CollapseLibrary_Click(object? sender, RoutedEventArgs e)
    {
        SetLibraryOpen(!_isLibraryOpen);
    }

    private void UpdateCollapsedLibraryText()
    {
        if (CollapsedLibraryText is null) return;
        CollapsedLibraryText.Text = L("Library_Title");
        CollapsedLibraryText.Foreground = _darkTheme ? Brush("#F8FAFC") : Brush("#1E293B");
    }

    private void SetLibraryOpen(bool isOpen)
    {
        _isLibraryOpen = isOpen;
        if (PinLibraryButton is not null) PinLibraryButton.IsVisible = isOpen;

        if (ComponentLibraryBorder is not null)
        {
            // Keep clipping off during the animated transition so rotated text/handles
            // don't pop; the collapsed state also needs unclipped rotated label.
            ComponentLibraryBorder.ClipToBounds = false;

            if (isOpen)
            {
                if (ComponentLibraryBorder.Width >= 180)
                    _libraryExpandedWidth = ComponentLibraryBorder.Width;
                ComponentLibraryBorder.MinWidth = 0;
                ComponentLibraryBorder.Width = _libraryExpandedWidth;
                ComponentLibraryBorder.Height = double.NaN;
                ComponentLibraryBorder.Opacity = 1;
            }
            else
            {
                if (ComponentLibraryBorder.Width >= 180)
                    _libraryExpandedWidth = ComponentLibraryBorder.Width;
                ComponentLibraryBorder.MinWidth = 0;
                ComponentLibraryBorder.Width = 36;
                ComponentLibraryBorder.Height = 260;

                // Свёрнутая панель возвращается к текущему краю дока (левому или правому),
                // даже если её перед этим открепили и переместили в центр экрана.
                _libraryDragStartPoint = null;
                _isLibraryFloating = false;
                _libraryFloatTransform.X = 0;
                _libraryFloatTransform.Y = 0;
                UpdateLibraryFloatingUi();
            }

            ComponentLibraryBorder.VerticalAlignment = VerticalAlignment.Top;
        }

        // Keep content visible during the short animation; fade it instead of hard toggling.
        var contentOpacity = isOpen ? 1.0 : 0.0;
        if (LibraryHeaderGrid is not null)
        {
            LibraryHeaderGrid.IsVisible = true;
            LibraryHeaderGrid.IsHitTestVisible = isOpen;
            LibraryHeaderGrid.Opacity = contentOpacity;
            LibraryHeaderGrid.Margin = isOpen ? new Thickness(13, 8, 8, 5) : new Thickness(3, 4, 3, 4);
        }
        if (LibraryTitleText is not null)
        {
            LibraryTitleText.IsVisible = true;
            LibraryTitleText.Opacity = contentOpacity;
        }
        if (LibraryResizeHandle is not null)
        {
            LibraryResizeHandle.IsVisible = true;
            LibraryResizeHandle.IsHitTestVisible = isOpen;
            LibraryResizeHandle.Opacity = contentOpacity;
        }
        if (ComponentSearchBox is not null)
        {
            ComponentSearchBox.IsVisible = true;
            ComponentSearchBox.IsHitTestVisible = isOpen;
            ComponentSearchBox.Opacity = contentOpacity;
        }
        if (LibraryScrollViewer is not null)
        {
            LibraryScrollViewer.IsVisible = true;
            LibraryScrollViewer.IsHitTestVisible = isOpen;
            LibraryScrollViewer.Opacity = contentOpacity;
        }

        if (CollapsedLibraryBar is not null)
        {
            CollapsedLibraryBar.IsVisible = true;
            CollapsedLibraryBar.IsHitTestVisible = !isOpen;
            CollapsedLibraryBar.Opacity = isOpen ? 0.0 : 1.0;
        }

        UpdateLibraryToggleUi();
        UpdateLibraryHeight();
    }

    private void MainWindow_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateLibraryHeight();
    }

    // Высота библиотеки следует за содержимым: свёрнутые категории занимают минимум,
    // раскрытые категории и подкатегории увеличивают панель, обратное закрытие — уменьшают.
    private void UpdateLibraryHeight()
    {
        if (!_isLibraryOpen || ComponentLibraryBorder is null || LibraryCategoriesPanel is null) return;

        var borderWidth = ComponentLibraryBorder.Width;
        if (!double.IsFinite(borderWidth) || borderWidth <= 0)
            borderWidth = ComponentLibraryBorder.Bounds.Width;
        var contentWidth = Math.Max(120, borderWidth - 21); // 8+8 отступы и 5 полоса ресайза

        static double OuterHeight(Control control, double width, double fallback)
        {
            if (!control.IsVisible) return 0;
            control.Measure(new Size(width, double.PositiveInfinity));
            var height = control.DesiredSize.Height;
            if (height <= 0) height = fallback;
            return height + control.Margin.Top + control.Margin.Bottom;
        }

        var headerHeight = OuterHeight(LibraryHeaderGrid, contentWidth, 24);
        var searchHeight = OuterHeight(ComponentSearchBox, contentWidth, 30);

        LibraryCategoriesPanel.Measure(new Size(contentWidth, double.PositiveInfinity));
        var categoriesHeight = LibraryCategoriesPanel.DesiredSize.Height
                               + LibraryCategoriesPanel.Margin.Top
                               + LibraryCategoriesPanel.Margin.Bottom;

        var desiredHeight = headerHeight + searchHeight + categoriesHeight + 2;
        var availableHeight = Math.Max(160, (Viewport?.Bounds.Height ?? Bounds.Height) - 32);

        ComponentLibraryBorder.VerticalAlignment = VerticalAlignment.Top;
        ComponentLibraryBorder.Height = Math.Clamp(desiredHeight, 120, availableHeight);
    }

    private void UpdateLibraryToggleUi()
    {
        if (CollapseLibraryIcon is not null)
            CollapseLibraryIcon.Text = _isLibraryOpen
                ? (_libraryDockedRight ? "▶" : "◀")
                : (_libraryDockedRight ? "◀" : "▶");

        if (CollapseLibraryButton is not null)
        {
            var tip = _isLibraryOpen ? $"{L("Library_Collapse")} (Ctrl+B)" : $"{L("Library_Expand")} (Ctrl+B)";
            ToolTip.SetTip(CollapseLibraryButton, tip);
        }
        if (ExpandLibraryButton is not null)
            ToolTip.SetTip(ExpandLibraryButton, $"{L("Library_Expand")} (Ctrl+B)");

        if (DockSideIcon is not null)
            DockSideIcon.Text = _libraryDockedRight ? "◨" : "◧";
        if (DockSideButton is not null)
            ToolTip.SetTip(DockSideButton, L(_libraryDockedRight ? "Library_DockLeft" : "Library_DockRight"));

        UpdateToolbarToggleUi();
    }

    private void UndoToolbar_Click(object? sender, RoutedEventArgs e)
    {
        if (!_simulator.IsRunning) UndoLastAction();
        else StatusText.Text = L("Sim_Stop_Before_Undo");
    }

    private void RotateToolbar_Click(object? sender, RoutedEventArgs e)
    {
        if (!_simulator.IsRunning) RotateSelected();
        else StatusText.Text = L("Sim_Stop_Before_Rotate");
    }

    private void DeleteToolbar_Click(object? sender, RoutedEventArgs e)
    {
        if (!_simulator.IsRunning) DeleteSelected();
    }

    private void WireColorToolbar_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control target)
            BuildWireColorMenu(target).Open(target);
    }

    private void CloseShortCircuitCallout_Click(object? sender, RoutedEventArgs e)
    {
        _shortCircuitCalloutDismissed = true;
        if (ShortCircuitCallout is not null)
            ShortCircuitCallout.IsVisible = false;
    }

    private void UpdateShortCircuitCalloutPosition()
    {
        if (ShortCircuitCallout is null || !ShortCircuitCallout.IsVisible) return;

        Point worldPt;
        if (_simulator.ShortCircuitPoints.Count > 0)
            worldPt = new Point(_simulator.ShortCircuitPoints[0].X, _simulator.ShortCircuitPoints[0].Y);
        else if (_simulator.ShortCircuitComponentIds.FirstOrDefault() is Guid compId &&
                 _project.Components.FirstOrDefault(c => c.Id == compId) is { } faultComp)
            worldPt = new Point(faultComp.X, faultComp.Y);
        else
            worldPt = new Point(200, 200);

        var vx = worldPt.X * _zoom + _panTransform.X + 18;
        var vy = worldPt.Y * _zoom + _panTransform.Y - 24;

        var maxX = Math.Max(12, Viewport.Bounds.Width - 325);
        var maxY = Math.Max(12, Viewport.Bounds.Height - 95);
        ShortCircuitCallout.Margin = new Thickness(
            Math.Clamp(vx, 12, maxX),
            Math.Clamp(vy, 12, maxY),
            0, 0);
    }

    private void CheckAndNotifyShortCircuit()
    {
        if (ShortCircuitCallout is null) return;

        // Если произошло КЗ — фиксируем сообщение и держим подсказку открытой
        if (_simulator.IsRunning && _simulator.HasShortCircuit)
        {
            _stickyShortCircuitMessage = string.IsNullOrWhiteSpace(_simulator.ShortCircuitDetails)
                ? _simulator.Message
                : _simulator.ShortCircuitDetails;
            _shortCircuitCalloutDismissed = false;
        }

        // Подсказка скрывается только если пользователь нажал '×' или остановил симуляцию
        if (!_simulator.IsRunning || _shortCircuitCalloutDismissed || string.IsNullOrEmpty(_stickyShortCircuitMessage))
        {
            ShortCircuitCallout.IsVisible = false;
            return;
        }

        ShortCircuitCalloutTitle.Text = L("Short_Circuit_Title");
        ShortCircuitCalloutText.Text = _stickyShortCircuitMessage;

        if (_darkTheme)
        {
            ShortCircuitCallout.Background = Brush("#2B1618");
            ShortCircuitCallout.BorderBrush = Brush("#EF4444");
            ShortCircuitCalloutTitle.Foreground = Brush("#FCA5A5");
            ShortCircuitCalloutText.Foreground = Brush("#FECACA");
            CloseShortCircuitCalloutButton.Foreground = Brush("#FCA5A5");
        }
        else
        {
            ShortCircuitCallout.Background = Brush("#FEF2F2");
            ShortCircuitCallout.BorderBrush = Brush("#EF4444");
            ShortCircuitCalloutTitle.Foreground = Brush("#DC2626");
            ShortCircuitCalloutText.Foreground = Brush("#7F1D1D");
            CloseShortCircuitCalloutButton.Foreground = Brush("#991B1B");
        }

        ShortCircuitCallout.IsVisible = true;
        UpdateShortCircuitCalloutPosition();
    }

    
    private void NewProject()
    {
        
        StopSimulationInternal();
        SaveCameraState();
        SaveCurrentTabState();

        var doc = new ProjectDocument { Name = "Untitled", SchemaVersion = 4 };
        var tab = new ProjectTab { Project = doc, FilePath = null };
        _tabs.Add(tab);

        _selectedWireIds.Clear();
        _activeTab = null;
        SwitchToTab(tab);
        StatusText.Text = L("Ready_Status");
    }

    private void Canvas_MiddleMouseDown(object? sender, PointerPressedEventArgs e)
    {
        var kind = e.GetCurrentPoint(Viewport).Properties.PointerUpdateKind;
        var isMiddle = kind == PointerUpdateKind.MiddleButtonPressed;
        var isHandLeft = kind == PointerUpdateKind.LeftButtonPressed && (_handMode || _spacePanning);

        if (!isMiddle && !isHandLeft) return;

        if (isMiddle && e.ClickCount >= 2)
        {
            _panning = false;
            if (ReferenceEquals(e.Pointer.Captured, Viewport)) e.Pointer.Capture(null);
            FitSchematicToViewport();
            _gridLayer?.SetZoom(_zoom);
            ZoomStatusText.Text = $"{Math.Round(_zoom * 100)}%";
            e.Handled = true;
            return;
        }

        _panning = true;
        _panLastPoint = e.GetPosition(Viewport);
        _pointer = e.Pointer;
        e.Pointer.Capture(Viewport);
        Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Handled = true;
    }

    private void Canvas_MiddleMouseMove(object? sender, PointerEventArgs e)
    {
        if (!_panning) return;
        var props = e.GetCurrentPoint(Viewport).Properties;
        if (!props.IsMiddleButtonPressed && !props.IsLeftButtonPressed)
        {
            _panning = false;
            if (ReferenceEquals(e.Pointer.Captured, Viewport)) e.Pointer.Capture(null);
            Cursor = new Cursor(_handMode || _spacePanning ? StandardCursorType.Hand : StandardCursorType.Arrow);
            return;
        }

        UpdateShortCircuitCalloutPosition();
        var current = e.GetPosition(Viewport);
        _panTransform.X += current.X - _panLastPoint.X;
        _panTransform.Y += current.Y - _panLastPoint.Y;
        _panLastPoint = current;
        e.Handled = true;
    }

    private void Canvas_MiddleMouseUp(object? sender, PointerReleasedEventArgs e)
    {
        if (!_panning) return;
        if (e.InitialPressMouseButton is not (MouseButton.Middle or MouseButton.Left)) return;

        _panning = false;
        _pointer = e.Pointer;
        if (ReferenceEquals(e.Pointer.Captured, Viewport))
            e.Pointer.Capture(null);
        Cursor = new Cursor(_handMode || _spacePanning ? StandardCursorType.Hand : StandardCursorType.Arrow);
        SaveCameraState();
        e.Handled = true;
    }

    private void Canvas_MouseWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0) return;
        var oldZoom = _zoom;
        var p = e.GetPosition(Viewport);
        // Шаг 1.15 вместо 1.1 — зум работает быстро и отзывчиво
        var zoomFactor = e.Delta.Y > 0 ? 1.15 : (1.0 / 1.15);
        _zoom = Math.Clamp(_zoom * zoomFactor, 0.35, 3.0);
        var ratio = _zoom / oldZoom;

        UpdateShortCircuitCalloutPosition();
        _gridLayer?.SetZoom(_zoom);
        _panTransform.X = p.X - (p.X - _panTransform.X) * ratio;
        _panTransform.Y = p.Y - (p.Y - _panTransform.Y) * ratio;
        _zoomTransform.ScaleX = _zoom;
        _zoomTransform.ScaleY = _zoom;
        Redraw();
        ZoomStatusText.Text = $"{Math.Round(_zoom * 100)}%";

        _showingZoomStatus = true;
        StatusText.Text = $"{L("Zoom_Status")} {Math.Round(_zoom * 100)}%.";
        e.Handled = true;
    }

    // Mouse coordinates from the transformed Canvas can vary with its render transform.
    // Convert viewport coordinates explicitly so zoom and drag use the same world space.
    private Point GetWorldPosition(PointerEventArgs e)
    {
        var point = e.GetPosition(Viewport);
        return new Point((point.X - _panTransform.X) / _zoom, (point.Y - _panTransform.Y) / _zoom);
    }

    private void Canvas_DragLeave(object? sender, DragEventArgs e)
    {
        _dragOverCanvas = false;
        _hoveredInsertWireId = null;
        Redraw();
        if (!_dragOverCanvas) return;
        _dragOverCanvas = false;
        Redraw();
    }

    private void Canvas_DragOver(object? sender, DragEventArgs e)
    {
        var item = _dragInFlight ?? (e.Data.Get("circuitforge/palette-item") is string title
            ? _palette.FirstOrDefault(x => x.Title == title)
            : null);
        var canDrop = !_simulator.IsRunning && item is not null;
        e.DragEffects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;

        if (canDrop)
        {
            var point = e.GetPosition(Viewport);
            var worldPos = new Point(
                (point.X - _panTransform.X) / _zoom,
                (point.Y - _panTransform.Y) / _zoom);

            var prevHoverWire = _hoveredInsertWireId;
            var insertHit = item!.Kind is ComponentKind k
                ? FindWireForInlineInsert(k, worldPos, ComponentTerminals.IsPowerMarker(k) ? 90 : 0)
                : null;
            _hoveredInsertWireId = insertHit?.Wire.Id;

            var snappedChanged = Snap(worldPos.X) != Snap(_cursorPosition.X) ||
                                 Snap(worldPos.Y) != Snap(_cursorPosition.Y) ||
                                 prevHoverWire != _hoveredInsertWireId ||
                                 !_dragOverCanvas;
            _cursorPosition = worldPos;
            _dragOverCanvas = true;
            if (snappedChanged)
                Redraw();
        }

        e.Handled = true;
    }

    private void Canvas_Drop(object? sender, DragEventArgs e)
    {
        DisableHandMode();
        _dragOverCanvas = false;
        _hoveredInsertWireId = null;
        var item = _dragInFlight ?? (e.Data.Get("circuitforge/palette-item") is string title
            ? _palette.FirstOrDefault(x => x.Title == title)
            : null);
        if (_simulator.IsRunning || item is null || item.Kind is not ComponentKind kind)
            return;

        var point = e.GetPosition(Viewport);
        var worldPosition = new Point(
            (point.X - _panTransform.X) / _zoom,
            (point.Y - _panTransform.Y) / _zoom);

        var defaultRot = ComponentTerminals.IsPowerMarker(kind) ? 90 : 0;
        var insertHit = FindWireForInlineInsert(kind, worldPosition, defaultRot);

        PushUndoState();
        var component = new ComponentModel
        {
            Kind = kind,
            Tag = GetPlacementTag(kind, item.DefaultTag),
            X = insertHit?.SnapX ?? Snap(worldPosition.X),
            Y = insertHit?.SnapY ?? Snap(worldPosition.Y),
            Rotation = insertHit?.Rotation ?? defaultRot,
            Phases = 1,
            Voltage = 230
        };
        _project.Components.Add(component);
        if (insertHit is { } hit)
            SplitWireWithComponent(hit.Wire, hit.SegmentIndex, hit.Path, component);

        _placingKind = null;
        _wireMode = false;
        _wireStart = null;
        _wireWaypoints.Clear();
        ClearLineChain();
        _drawingShapeStart = null;
        _selected = component;
        _selectedComponentIds.Clear();
        _selectedComponentIds.Add(component.Id);
        _selectedWireId = null;
        RefreshSelectedStatus();
        Redraw();
        StatusText.Text = insertHit is not null
            ? L("Wire_Split_Inserted", component.Tag)
            : L("Placed_Single", component.Tag);
        e.Handled = true;
    }

    private Guid? HitWire(Point point)
    {
        var tolerance = Math.Clamp(7 / _zoom, 3, 14);
        foreach (var wire in _project.Wires.AsEnumerable().Reverse())
        {
            var aComp = _project.Components.FirstOrDefault(c => c.Id == wire.StartComponentId);
            var bComp = _project.Components.FirstOrDefault(c => c.Id == wire.EndComponentId);
            if (aComp is null || bComp is null) continue;

            var a = TerminalPosition(aComp, wire.StartTerminalId);
            var b = TerminalPosition(bComp, wire.EndTerminalId);
            var path = BuildWirePath(a, b, wire.Waypoints?.Select(p => new Point(p.X, p.Y)));
            for (var i = 0; i < path.Count - 1; i++)
                if (DistanceToSegment(point, path[i], path[i + 1]) <= tolerance)
                    return wire.Id;
        }
        return null;
    }

    private (Guid WireId, int Segment)? HitWireSegment(Point point)
    {
        var tolerance = Math.Clamp(9 / _zoom, 4, 16);
        foreach (var wire in _project.Wires.AsEnumerable().Reverse())
        {
            var aComp = _project.Components.FirstOrDefault(c => c.Id == wire.StartComponentId);
            var bComp = _project.Components.FirstOrDefault(c => c.Id == wire.EndComponentId);
            if (aComp is null || bComp is null) continue;
            var path = BuildWirePath(TerminalPosition(aComp, wire.StartTerminalId), TerminalPosition(bComp, wire.EndTerminalId), wire.Waypoints?.Select(p => new Point(p.X, p.Y)));
            for (var i = 0; i < path.Count - 1; i++)
                if (DistanceToSegment(point, path[i], path[i + 1]) <= tolerance) return (wire.Id, i);
        }
        return null;
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var dx = b.X - a.X; var dy = b.Y - a.Y;
        if (dx == 0 && dy == 0) return Len(p - a);
        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return Len(p - new Point(a.X + t * dx, a.Y + t * dy));
    }

private static bool IsInlineTwoTerminalKind(ComponentKind kind)
    {
        if (ComponentTerminals.IsPowerMarker(kind) ||
            kind is ComponentKind.WireJunction or ComponentKind.AcMotor1P)
            return false;

        var temp = new ComponentModel { Kind = kind };
        return ComponentTerminals.Get(temp).Count == 2;
    }

    private (WireModel Wire, int SegmentIndex, IReadOnlyList<Point> Path, double SnapX, double SnapY, int Rotation)?
        FindWireForInlineInsert(ComponentKind kind, Point cursor, int currentRotation)
    {
        if (!IsInlineTwoTerminalKind(kind)) return null;

        var probe = new ComponentModel { Kind = kind, Rotation = 0 };
        var terms = ComponentTerminals.Get(probe);
        if (terms.Count != 2) return null;

        var isNaturallyVertical = Math.Abs(terms[0].OffsetY - terms[1].OffsetY) >= Math.Abs(terms[0].OffsetX - terms[1].OffsetX);
        var tolerance = Math.Clamp(18.0 / _zoom, 10.0, 26.0);

        WireModel? bestWire = null;
        int bestSeg = 0;
        IReadOnlyList<Point>? bestPath = null;
        double bestDist = tolerance;
        double bestX = Snap(cursor.X), bestY = Snap(cursor.Y);
        int bestRot = currentRotation;

        foreach (var wire in _project.Wires.AsEnumerable().Reverse())
        {
            var aComp = _project.Components.FirstOrDefault(c => c.Id == wire.StartComponentId);
            var bComp = _project.Components.FirstOrDefault(c => c.Id == wire.EndComponentId);
            if (aComp is null || bComp is null) continue;

            var path = BuildWirePath(
                TerminalPosition(aComp, wire.StartTerminalId),
                TerminalPosition(bComp, wire.EndTerminalId),
                wire.Waypoints?.Select(p => new Point(p.X, p.Y)));

            for (var i = 0; i < path.Count - 1; i++)
            {
                var p1 = path[i];
                var p2 = path[i + 1];
                var d = DistanceToSegment(cursor, p1, p2);
                if (d > bestDist) continue;

                var isSegHorizontal = Math.Abs(p1.Y - p2.Y) <= Math.Abs(p1.X - p2.X);
                bestDist = d;
                bestWire = wire;
                bestSeg = i;
                bestPath = path;

                if (isSegHorizontal)
                {
                    bestX = Math.Clamp(Snap(cursor.X), Math.Min(p1.X, p2.X), Math.Max(p1.X, p2.X));
                    bestY = p1.Y;
                    bestRot = isNaturallyVertical
                        ? (currentRotation % 180 != 0 ? currentRotation : 90)
                        : (currentRotation % 180 == 0 ? currentRotation : 0);
                }
                else
                {
                    bestX = p1.X;
                    bestY = Math.Clamp(Snap(cursor.Y), Math.Min(p1.Y, p2.Y), Math.Max(p1.Y, p2.Y));
                    bestRot = isNaturallyVertical
                        ? (currentRotation % 180 == 0 ? currentRotation : 0)
                        : (currentRotation % 180 != 0 ? currentRotation : 90);
                }
            }
        }

        return bestWire is not null && bestPath is not null
            ? (bestWire, bestSeg, bestPath, bestX, bestY, bestRot)
            : null;
    }

private (WireModel Wire, int SegmentIndex, IReadOnlyList<Point> Path, ComponentModel Ghost)? GetActiveInlinePreview()
    {
        if (_simulator.IsRunning || _hoveredInsertWireId is null) return null;

        if (_dragging && _dragOrigins.Count == 1)
        {
            var moved = _project.Components.FirstOrDefault(c => _dragOrigins.ContainsKey(c.Id));
            if (moved is not null)
            {
                var hit = FindWireForInlineInsert(moved.Kind, new Point(moved.X, moved.Y), moved.Rotation);
                if (hit is { } h && h.Wire.Id == _hoveredInsertWireId)
                    return (h.Wire, h.SegmentIndex, h.Path, moved);
            }
        }

        var previewKind = _placingKind ?? (_dragOverCanvas ? _dragInFlight?.Kind : null);
        if (previewKind is ComponentKind pk)
        {
            var baseRot = _placingKind is not null
                ? _placingRotation
                : (ComponentTerminals.IsPowerMarker(pk) ? 90 : 0);
            var hit = FindWireForInlineInsert(pk, _cursorPosition, baseRot);
            if (hit is { } h && h.Wire.Id == _hoveredInsertWireId)
            {
                var ghost = new ComponentModel
                {
                    Kind = pk,
                    Tag = "?",
                    X = h.SnapX,
                    Y = h.SnapY,
                    Rotation = h.Rotation
                };
                return (h.Wire, h.SegmentIndex, h.Path, ghost);
            }
        }

        return null;
    }
    private void SplitWireWithComponent(WireModel wire, int segmentIndex, IReadOnlyList<Point> path, ComponentModel comp)
    {
        var terms = ComponentTerminals.Get(comp);
        if (terms.Count != 2) return;

        var termA = terms[0];
        var termB = terms[1];
        var posA = TerminalPosition(comp, termA.Id);
        var posB = TerminalPosition(comp, termB.Id);

        var p1 = path[segmentIndex];
        var p2 = path[segmentIndex + 1];
        var segVecX = p2.X - p1.X;
        var segVecY = p2.Y - p1.Y;
        var termVecX = posB.X - posA.X;
        var termVecY = posB.Y - posA.Y;

        if (segVecX * termVecX + segVecY * termVecY < 0)
            (termA, termB) = (termB, termA);

        var firstWaypoints = path.Skip(1).Take(segmentIndex)
            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();
        var secondWaypoints = path.Skip(segmentIndex + 1).Take(Math.Max(0, path.Count - segmentIndex - 2))
            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();

        _project.Wires.Remove(wire);
        _project.Wires.Add(new WireModel
        {
            StartComponentId = wire.StartComponentId,
            StartTerminalId = wire.StartTerminalId,
            EndComponentId = comp.Id,
            EndTerminalId = termA.Id,
            ColorKey = wire.ColorKey,
            Waypoints = firstWaypoints
        });
        _project.Wires.Add(new WireModel
        {
            StartComponentId = comp.Id,
            StartTerminalId = termB.Id,
            EndComponentId = wire.EndComponentId,
            EndTerminalId = wire.EndTerminalId,
            ColorKey = wire.ColorKey,
            Waypoints = secondWaypoints
        });
    }

    private bool TryGetSnapPointOnWire(Guid wireId, Point cursor, out Point snapPoint)
    {
        snapPoint = cursor;
        var wire = _project.Wires.FirstOrDefault(w => w.Id == wireId);
        if (wire is null) return false;
        var start = _project.Components.FirstOrDefault(c => c.Id == wire.StartComponentId);
        var end = _project.Components.FirstOrDefault(c => c.Id == wire.EndComponentId);
        if (start is null || end is null) return false;

        var path = BuildWirePath(
            TerminalPosition(start, wire.StartTerminalId),
            TerminalPosition(end, wire.EndTerminalId),
            wire.Waypoints?.Select(p => new Point(p.X, p.Y)));

        var bestDist = double.MaxValue;
        for (var i = 0; i < path.Count - 1; i++)
        {
            var pa = path[i];
            var pb = path[i + 1];
            var dx = pb.X - pa.X;
            var dy = pb.Y - pa.Y;
            var lenSq = dx * dx + dy * dy;
            var t = lenSq < 1e-9 ? 0 : Math.Clamp(((cursor.X - pa.X) * dx + (cursor.Y - pa.Y) * dy) / lenSq, 0, 1);
            var proj = new Point(pa.X + t * dx, pa.Y + t * dy);
            var dist = Len(cursor - proj);
            if (dist >= bestDist) continue;
            bestDist = dist;
            snapPoint = Math.Abs(dy) < 0.5
                ? new Point(Math.Clamp(Snap(cursor.X), Math.Min(pa.X, pb.X), Math.Max(pa.X, pb.X)), pa.Y)
                : new Point(pa.X, Math.Clamp(Snap(cursor.Y), Math.Min(pa.Y, pb.Y), Math.Max(pa.Y, pb.Y)));
        }
        return bestDist < double.MaxValue;
    }

    private void ConnectWireToWire(Guid targetWireId, Point cursor)
    {
        if (_wireStart is not TerminalRef source) return;
        var targetWire = _project.Wires.FirstOrDefault(w => w.Id == targetWireId);
        if (targetWire is null) return;
        var start = _project.Components.FirstOrDefault(c => c.Id == targetWire.StartComponentId);
        var end = _project.Components.FirstOrDefault(c => c.Id == targetWire.EndComponentId);
        var activeStart = _project.Components.FirstOrDefault(c => c.Id == source.ComponentId);
        if (start is null || end is null || activeStart is null) return;

        var originalPath = BuildWirePath(TerminalPosition(start, targetWire.StartTerminalId),
            TerminalPosition(end, targetWire.EndTerminalId), targetWire.Waypoints?.Select(p => new Point(p.X, p.Y)));
        var segmentIndex = 0;
        var nearest = originalPath[0];
        var bestDistance = double.MaxValue;
        for (var i = 0; i < originalPath.Count - 1; i++)
        {
            var a = originalPath[i];
            var b = originalPath[i + 1];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var lengthSquared = dx * dx + dy * dy;
            var t = lengthSquared < 1e-9 ? 0 : Math.Clamp(((cursor.X - a.X) * dx + (cursor.Y - a.Y) * dy) / lengthSquared, 0, 1);
            var point = new Point(a.X + t * dx, a.Y + t * dy);
            var distance = Len(cursor - point);
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            segmentIndex = i;
            nearest = Math.Abs(dy) < 0.5
                ? new Point(Math.Clamp(Snap(cursor.X), Math.Min(a.X, b.X), Math.Max(a.X, b.X)), a.Y)
                : new Point(a.X, Math.Clamp(Snap(cursor.Y), Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y)));
        }

        var junction = new ComponentModel { Kind = ComponentKind.WireJunction, Tag = "", X = nearest.X, Y = nearest.Y };
        var firstWaypoints = originalPath.Skip(1).Take(segmentIndex)
            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();
        var secondWaypoints = originalPath.Skip(segmentIndex + 1).Take(originalPath.Count - segmentIndex - 2)
            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();
        var activePath = BuildWirePath(TerminalPosition(activeStart, source.TerminalId), nearest, _wireWaypoints, _wirePreviewHorizFirst);
        var activeWaypoints = activePath.Skip(1).Take(Math.Max(0, activePath.Count - 2))
            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();

        PushUndoState();
        var originalEndId = targetWire.EndComponentId;
        var originalEndTerminal = targetWire.EndTerminalId;
        targetWire.EndComponentId = junction.Id;
        targetWire.EndTerminalId = "J";
        targetWire.Waypoints = firstWaypoints;
        _project.Components.Add(junction);
        _project.Wires.Add(new WireModel
        {
            StartComponentId = junction.Id,
            StartTerminalId = "J",
            EndComponentId = originalEndId,
            EndTerminalId = originalEndTerminal,
            ColorKey = targetWire.ColorKey,
            Waypoints = secondWaypoints
        });
        _project.Wires.Add(new WireModel
        {
            StartComponentId = source.ComponentId,
            StartTerminalId = source.TerminalId,
            EndComponentId = junction.Id,
            EndTerminalId = "J",
            ColorKey = _selectedWireColorKey,
            Waypoints = activeWaypoints
        });
        _wireStart = null;
        _wireWaypoints.Clear();
        _wireMode = false;
        _wirePreviewHorizFirst = null;
        StatusText.Text = L("Wire_Junction_Created");
    }

    private void Canvas_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pointer = e.Pointer;
        CursorHint.IsVisible = false;
        var kind = e.GetCurrentPoint(SchematicCanvas).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.LeftButtonPressed) Canvas_LeftDown(e);
        else if (kind == PointerUpdateKind.RightButtonPressed) Canvas_RightDown(e);
    }

    private void BeginInlineTextEdit(ComponentModel note)
    {
        _editingTextComponent = note;
        var vx = note.X * _zoom + _panTransform.X;
        var vy = note.Y * _zoom + _panTransform.Y;

        InlineTextEditor.Margin = new Thickness(Math.Max(5, vx - 10), Math.Max(5, vy - 14), 0, 0);
        InlineTextEditor.Text = string.IsNullOrWhiteSpace(note.Tag) ? L("Tool_Text_Default") : note.Tag;
        InlineTextEditor.Background = _darkTheme ? Brush("#1E242E") : Brushes.White;
        InlineTextEditor.Foreground = _darkTheme ? Brushes.White : Brushes.Black;
        InlineTextEditor.BorderBrush = Brush("#2563EB");
        InlineTextEditor.IsVisible = true;
        Redraw();

        Dispatcher.UIThread.Post(() =>
        {
            InlineTextEditor.Focus();
            InlineTextEditor.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void CommitInlineTextEdit(bool save)
    {
        if (_editingTextComponent is not { } note)
        {
            InlineTextEditor.IsVisible = false;
            return;
        }

        _editingTextComponent = null;
        InlineTextEditor.IsVisible = false;

        if (save)
        {
            var newText = InlineTextEditor.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(newText))
                newText = L("Tool_Text_Default");

            if (note.Tag != newText)
            {
                PushUndoState();
                note.Tag = newText;
            }
        }
        Redraw();
    }

    private void InlineTextEditor_KeyDown(object? sender, KeyEventArgs e)
    {
        if (InlineTextEditor.IsVisible) CommitInlineTextEdit(true);
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            CommitInlineTextEdit(true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CommitInlineTextEdit(false);
            e.Handled = true;
        }
    }

    private void InlineTextEditor_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (InlineTextEditor.IsVisible)
            CommitInlineTextEdit(true);
    }

    private async void EditTextNoteDialog(ComponentModel note)
    {
        var editor = new Window
        {
            Title = L("Tool_Text"), Width = 340, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false
        };
        var panel = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
        var input = new TextBox { Text = note.Tag, AcceptsReturn = true, MinHeight = 65, TextWrapping = TextWrapping.Wrap };
        var save = new Button { Content = L("Save_Action"), IsDefault = true, Width = 90, HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Center };
        save.Click += (_, _) =>
        {
            PushUndoState();
            note.Tag = string.IsNullOrWhiteSpace(input.Text) ? L("Tool_Text_Default") : input.Text.Trim();
            Redraw();
            editor.Close(true);
        };
        panel.Children.Add(new TextBlock { Text = L("Edit_Note_Prompt") });
        panel.Children.Add(input);
        panel.Children.Add(save);
        editor.Content = panel;
        editor.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        await editor.ShowDialog(this);
    }

    private void Canvas_LeftDown(PointerPressedEventArgs e)
    {
        SchematicCanvas.Focus();
        _cursorPosition = GetWorldPosition(e);

        // Если редактировался текст и кликнули мимо — сохраняем
        if (InlineTextEditor.IsVisible)
        {
            CommitInlineTextEdit(true);
        }

        // Двойной клик по тексту — редактирование прямо на месте!
        if (!_simulator.IsRunning && _placingKind is null && e.ClickCount == 2 && HitComponent(_cursorPosition) is { Kind: ComponentKind.TextLabel } textNote)
        {
            EditTextNoteDialog(textNote);
            e.Handled = true;
            return;
        }

        if (_handMode || _spacePanning)
        {
            _panning = true;
            _panLastPoint = e.GetPosition(Viewport);
            CaptureCanvas();
            Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Handled = true;
            return;
        }

        if (_simulator.IsRunning && _probeMode)
        {
            var term = FindNearestTerminal(_cursorPosition, Math.Clamp(12.0 / _zoom, 5.0, 16.0));
            if (term is null)
            {
                _probeA = null;
                _probeB = null;
                StatusText.Text = "Щупы: выберите первую клемму (красный щуп)";
            }
            else if (_probeA is null || _probeB is not null)
            {
                _probeA = term;
                _probeB = null;
                StatusText.Text = "Щупы: наведите или кликните на вторую клемму (чёрный щуп)";
            }
            else
            {
                _probeB = term;
                var aConnected = _simulator.IsTerminalConnectedToSource(_project, _probeA!.Value.ComponentId, _probeA.Value.TerminalId);
                var bConnected = _simulator.IsTerminalConnectedToSource(_project, _probeB.Value.ComponentId, _probeB.Value.TerminalId);
                var voltageText = (aConnected && bConnected)
                    ? $"{_simulator.GetVoltageBetween(_probeA.Value.ComponentId, _probeA.Value.TerminalId, _probeB.Value.ComponentId, _probeB.Value.TerminalId):0.0} V"
                    : "—";
                StatusText.Text = $"Замер: {voltageText}";
            }
            Redraw();
            e.Handled = true;
            return;
        }

        if (_isPlacingPaste)
        {
            CommitPastedPlacement(_cursorPosition);
            e.Handled = true;
            return;
        }

        // Двойной клик по таймерам и тегам
        if (!_simulator.IsRunning && _placingKind is null && e.ClickCount == 2 && HitComponent(_cursorPosition) is { } timerComp &&
            timerComp.Kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay)
        {
            EditTimerComponent(timerComp);
            e.Handled = true;
            return;
        }
        if (!_simulator.IsRunning && _placingKind is null && e.ClickCount == 2 && HitComponent(_cursorPosition) is { } breaker &&
            breaker.Kind is ComponentKind.Coil or ComponentKind.Lamp or ComponentKind.BlinkingLamp or ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN or ComponentKind.Breaker2P or ComponentKind.Breaker3P or ComponentKind.Breaker3PN or ComponentKind.Rcd1PN or ComponentKind.Rcd3PN or ComponentKind.ThermalRelay or 
            ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P or ComponentKind.PushButtonNO or ComponentKind.PushButtonNC or ComponentKind.PushButtonNO_NC or ComponentKind.PushButtonCon or ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC or ComponentKind.ToggleSwitchNO_NC or 
            ComponentKind.ToggleSwitchCon or ComponentKind.CrossoverSwitch or ComponentKind.AuxContactNO or ComponentKind.AuxContactNC or ComponentKind.AuxContactNO_NC or ComponentKind.ConContact or ComponentKind.OverloadNC or ComponentKind.OverloadNO or ComponentKind.ThermalRelayAuxNC or ComponentKind.ThermalRelayAuxNO_NC or 
            ComponentKind.DcMotor or ComponentKind.AcMotor or ComponentKind.AcMotor1P or ComponentKind.AcMotorStarDelta or ComponentKind.TimerOnContactNO or ComponentKind.TimerOnContactNC or ComponentKind.TimerOffContactNO or ComponentKind.TimerOffContactNC or ComponentKind.TimerOnOffContactNO_NC or ComponentKind.Fuse or ComponentKind.Bell or ComponentKind.Siren)
        {
            EditComponentTag(breaker);
            e.Handled = true;
            return;
        }

        if (!_simulator.IsRunning)
        {
            // 1. Переподключение конца — ТОЛЬКО за оранжевую ручку уже выделенного провода
            if (!_wireMode && _placingKind is null && _selectedWireId is Guid selWireId)
            {
                var selWire = _project.Wires.FirstOrDefault(w => w.Id == selWireId);
                if (selWire is not null)
                {
                    var sc = _project.Components.FirstOrDefault(c => c.Id == selWire.StartComponentId);
                    var ec = _project.Components.FirstOrDefault(c => c.Id == selWire.EndComponentId);
                    if (sc is not null && ec is not null)
                    {
                        var handleRadius = Math.Clamp(6.5 / _zoom, 4.0, 9.0);
                        if (Len(_cursorPosition - TerminalPosition(sc, selWire.StartTerminalId)) <= handleRadius)
                        {
                            BeginWireReconnect(selWire, reconnectStart: true);
                            e.Handled = true;
                            return;
                        }
                        if (Len(_cursorPosition - TerminalPosition(ec, selWire.EndTerminalId)) <= handleRadius)
                        {
                            BeginWireReconnect(selWire, reconnectStart: false);
                            e.Handled = true;
                            return;
                        }
                    }
                }
            }

            // 2. Клик или протяжка на клемме
            var terminalHit = FindNearestTerminal(_cursorPosition, Math.Clamp(6.0 / _zoom, 3.5, 8.5));
            if (_wireMode && _wireStart is not null)
            {
                if (terminalHit is TerminalRef target &&
                    !(target.ComponentId == _wireStart.Value.ComponentId && target.TerminalId == _wireStart.Value.TerminalId))
                {
                    var a = _project.Components.FirstOrDefault(c => c.Id == _wireStart.Value.ComponentId);
                    var b = _project.Components.FirstOrDefault(c => c.Id == target.ComponentId);
                    if (a is not null && b is not null)
                    {
                        PushUndoState();
                        var startPt = TerminalPosition(a, _wireStart.Value.TerminalId);
                        var endPt = TerminalPosition(b, target.TerminalId);
                        var path = BuildWirePath(startPt, endPt, _wireWaypoints, _wirePreviewHorizFirst);
                        _project.Wires.Add(new WireModel
                        {
                            StartComponentId = a.Id,
                            StartTerminalId = _wireStart.Value.TerminalId,
                            EndComponentId = b.Id,
                            EndTerminalId = target.TerminalId,
                            ColorKey = _selectedWireColorKey,
                            Waypoints = path.Skip(1).Take(Math.Max(0, path.Count - 2)).Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList()
                        });
                        CancelWireDraft();
                        StatusText.Text = L("Wire_Routed");
                        Redraw();
                        e.Handled = true;
                        return;
                    }
                }

                // Повторный клик по стартовой клемме не должен хватать провод под ней.
                if (terminalHit is not null)
                {
                    Redraw();
                    e.Handled = true;
                    return;
                }

                var wireHit = HitWire(_cursorPosition);
                if (wireHit is Guid hitWireId)
                {
                    ConnectWireToWire(hitWireId, _cursorPosition);
                    _wirePreviewHorizFirst = null;
                    Redraw();
                    e.Handled = true;
                    return;
                }

                LockWireCorner(_cursorPosition);
                Redraw();
                e.Handled = true;
                return;
            }
            else if (_placingKind is null && terminalHit is TerminalRef startTerminal)
            {
                // Пакетное соединение (несколько фаз сразу) — только с зажатым Shift
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    HandleTerminalBatchClick((startTerminal.ComponentId, startTerminal.TerminalId));
                    Redraw();
                    e.Handled = true;
                    return;
                }

                // Обычный старт провода (работает и клик-клик, и зажал-протянул)
                ClearTerminalBatch();
                _terminalPressPosition = _cursorPosition;
                _wireStart = startTerminal;
                _wireMode = true;
                _wireWaypoints.Clear();
                _wirePreviewHorizFirst = null;
                CaptureCanvas();
                StatusText.Text = L("Wire_Mode_Status", CurrentWireColorLabel());
                Redraw();
                e.Handled = true;
                return;
            }
        }

        // Режим рисования фигур (AutoCAD стиль: точка 1 -> точка 2).
        // Линия продолжается цепочкой от последней точки до замыкания на первую или до отмены.
        if (_placingKind is ComponentKind.DrawLine or ComponentKind.DrawRectangle or ComponentKind.DrawEllipse)
        {
            var snapped = new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
            if (_drawingShapeStart is null)
            {
                _drawingShapeStart = snapped;
                CaptureCanvas();
                Redraw();
                e.Handled = true;
                return;
            }

            if (_lineChainActive && _lineChainFirstPoint is Point firstChainPoint &&
                Len(snapped - firstChainPoint) <= Math.Clamp(12.0 / _zoom, 6.0, 18.0) &&
                Len(snapped - _drawingShapeStart.Value) >= 4)
            {
                FinishDrawingShape(firstChainPoint);
                ClearLineChain();
                _drawingShapeStart = null;
                ReleaseCapture();
                StatusText.Text = L("Placed_Single", L("Tool_Line"));
                Redraw();
                e.Handled = true;
                return;
            }

            FinishDrawingShape(snapped);
            e.Handled = true;
            return;
        }

        // Создание текста прямо под курсором
        if (_placingKind == ComponentKind.TextLabel)
        {
            PushUndoState();
            var note = new ComponentModel
            {
                Kind = ComponentKind.TextLabel,
                Tag = L("Tool_Text_Default"),
                X = Snap(_cursorPosition.X),
                Y = Snap(_cursorPosition.Y)
            };
            _project.Components.Add(note);
            _selected = note;
            _selectedComponentIds.Clear();
            _selectedComponentIds.Add(note.Id);
            Redraw();
            EditTextNoteDialog(note);
            e.Handled = true;
            return;
        }

        // Размещение элемента схемы из библиотеки по клику
        if (_placingKind is ComponentKind placingKind)
        {
            var item = _palette.FirstOrDefault(x => x.Kind == placingKind);
            var defaultTag = item?.DefaultTag ?? placingKind.ToString();
            var insertHit = FindWireForInlineInsert(placingKind, _cursorPosition, _placingRotation);

            PushUndoState();
            var component = new ComponentModel
            {
                Kind = placingKind,
                Tag = GetPlacementTag(placingKind, defaultTag),
                X = insertHit?.SnapX ?? Snap(_cursorPosition.X),
                Y = insertHit?.SnapY ?? Snap(_cursorPosition.Y),
                Rotation = insertHit?.Rotation ?? _placingRotation,
                Phases = placingKind == ComponentKind.AcSupply ? _pendingAcPhases : 1,
                Voltage = placingKind == ComponentKind.AcSupply ? _pendingAcVoltage : 230
            };
            _project.Components.Add(component);
            if (insertHit is { } wireSplitHit)
                SplitWireWithComponent(wireSplitHit.Wire, wireSplitHit.SegmentIndex, wireSplitHit.Path, component);

            _hoveredInsertWireId = null;
            _wireMode = false;
            _wireStart = null;
            _wireWaypoints.Clear();
            ClearLineChain();
            _drawingShapeStart = null;
            _selected = component;
            _selectedComponentIds.Clear();
            _selectedComponentIds.Add(component.Id);
            _selectedWireId = null;
            RefreshSelectedStatus();
            Redraw();
            StatusText.Text = insertHit is not null
                ? L("Wire_Split_Inserted", component.Tag)
                : L("Placed_Single", component.Tag);
            e.Handled = true;
            return;
        }

        // Размер текста меняется за один маркер в правом нижнем углу
        if (!_simulator.IsRunning && _selected is { Kind: ComponentKind.TextLabel } selectedText)
        {
            var tol = Math.Clamp(12.0 / _zoom, 6.0, 18.0);
            if (Len(_cursorPosition - GetTextResizeHandle(selectedText)) <= tol)
            {
                PushUndoState();
                _resizingTextId = selectedText.Id;
                _resizingTextStartFontSize = selectedText.FontSize > 0 ? selectedText.FontSize : 13;
                _resizingTextStartPt = _cursorPosition;
                CaptureCanvas();
                Redraw();
                e.Handled = true;
                return;
            }
        }

        if (!_simulator.IsRunning && _selected is { Kind: ComponentKind.DrawRectangle } selectedRect)
        {
            var bw = selectedRect.CustomWidth > 0 ? selectedRect.CustomWidth : 80;
            var bh = selectedRect.CustomHeight > 0 ? selectedRect.CustomHeight : 50;
            var corners = new[]
            {
                new Point(selectedRect.X - bw / 2.0, selectedRect.Y - bh / 2.0),
                new Point(selectedRect.X + bw / 2.0, selectedRect.Y - bh / 2.0),
                new Point(selectedRect.X + bw / 2.0, selectedRect.Y + bh / 2.0),
                new Point(selectedRect.X - bw / 2.0, selectedRect.Y + bh / 2.0)
            };
            var tol = Math.Clamp(12.0 / _zoom, 6.0, 18.0);
            for (var ci = 0; ci < 4; ci++)
            {
                if (Len(_cursorPosition - corners[ci]) <= tol)
                {
                    PushUndoState();
                    _resizingBoxId = selectedRect.Id;
                    _resizingCornerIndex = ci;
                    _resizingBoxAnchor = corners[(ci + 2) % 4];
                    CaptureCanvas();
                    Redraw();
                    e.Handled = true;
                    return;
                }
            }
        }

        if (!_simulator.IsRunning && _selected is { Kind: ComponentKind.DrawEllipse } selectedEllipse)
        {
            var ew = selectedEllipse.CustomWidth > 0 ? selectedEllipse.CustomWidth : 70;
            var eh = selectedEllipse.CustomHeight > 0 ? selectedEllipse.CustomHeight : 50;
            var tol = Math.Clamp(12.0 / _zoom, 6.0, 18.0);

            // Сначала проверяем треугольник под кругом (20 = растяжение с сохранением площади)
            var areaHandle = new Point(selectedEllipse.X, selectedEllipse.Y + eh / 2.0 + 12);
            if (Len(_cursorPosition - areaHandle) <= tol)
            {
                PushUndoState();
                _resizingBoxId = selectedEllipse.Id;
                _resizingCornerIndex = 20;
                _resizingBoxStartWidth = ew;
                _resizingBoxStartHeight = eh;
                _resizingStartCursor = _cursorPosition;
                CaptureCanvas();
                Redraw();
                e.Handled = true;
                return;
            }

            // 4 угловых маркера рамки (10..13 = пропорциональное масштабирование от центра)
            var corners = new[]
            {
                new Point(selectedEllipse.X - ew / 2.0, selectedEllipse.Y - eh / 2.0),
                new Point(selectedEllipse.X + ew / 2.0, selectedEllipse.Y - eh / 2.0),
                new Point(selectedEllipse.X + ew / 2.0, selectedEllipse.Y + eh / 2.0),
                new Point(selectedEllipse.X - ew / 2.0, selectedEllipse.Y + eh / 2.0)
            };
            for (var pi = 0; pi < corners.Length; pi++)
            {
                if (Len(_cursorPosition - corners[pi]) <= tol)
                {
                    PushUndoState();
                    _resizingBoxId = selectedEllipse.Id;
                    _resizingCornerIndex = 10 + pi;
                    _resizingBoxStartWidth = ew;
                    _resizingBoxStartHeight = eh;
                    _resizingStartCursor = _cursorPosition;
                    CaptureCanvas();
                    Redraw();
                    e.Handled = true;
                    return;
                }
            }
        }

        // Проверка захвата вершин линии / ломаной
        if (!_simulator.IsRunning && _selected is { Kind: ComponentKind.DrawLine } selectedLine)
        {
            var pts = GetPolylineWorldPoints(selectedLine);
            var tol = Math.Clamp(12.0 / _zoom, 6.0, 18.0);
            var bestIdx = -1;
            var bestDist = double.MaxValue;
            for (var i = 0; i < pts.Count; i++)
            {
                var d = Len(_cursorPosition - pts[i]);
                if (d <= tol && d < bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }
            if (bestIdx >= 0)
            {
                PushUndoState();
                _resizingLineId = selectedLine.Id;
                _resizingLineVertexIndex = bestIdx;
                _resizingLineStart = bestIdx == 0;
                CaptureCanvas();
                Redraw();
                e.Handled = true;
                return;
            }
        }

        var wireSegmentHit = HitWireSegment(_cursorPosition);
        if (!_simulator.IsRunning && wireSegmentHit is { } segmentHit)
        {
            var shiftWire = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            _selected = null;
            _selectedComponentIds.Clear();

            if (shiftWire)
            {
                if (!_selectedWireIds.Add(segmentHit.WireId))
                    _selectedWireIds.Remove(segmentHit.WireId);
                _selectedWireId = _selectedWireIds.LastOrDefault();
                if (_selectedWireIds.Count == 0) _selectedWireId = null;
                Redraw();
                return;
            }

            _selectedWireId = null;
            _selectedWireIds.Clear();
            foreach (var wid in GetThroughWireChain(segmentHit.WireId))
                _selectedWireIds.Add(wid);
            _selectedWireId = segmentHit.WireId;

            var wire = _project.Wires.First(w => w.Id == segmentHit.WireId);
            var startComp = _project.Components.First(c => c.Id == wire.StartComponentId);
            var endComp = _project.Components.First(c => c.Id == wire.EndComponentId);
            var sp = TerminalPosition(startComp, wire.StartTerminalId);
            var ep = TerminalPosition(endComp, wire.EndTerminalId);

            _wireMoveOriginalPath = BuildWirePath(sp, ep, wire.Waypoints?.Select(p => new Point(p.X, p.Y)));
            _movingWireId = wire.Id; _movingWireSegment = segmentHit.Segment; _wireMoveStart = _cursorPosition;
            _wireMoveThresholdPassed = false;
            CaptureCanvas();
            StatusText.Text = L("Wire_Edit_Segment");
            Redraw();
            return;
        }

        var hit = HitComponent(_cursorPosition);
        if (_simulator.IsRunning)
        {
            _selected = hit;
            if (hit is null) return;
            InteractWithComponent(hit);
            return;
        }

        _selectedWireIds.Clear();
        _selectedWireId = null;
        if (hit is null)
        {
            _selected = null;
            _selectedComponentIds.Clear();
            _selectingArea = true;
            _selectionStart = _cursorPosition;
            _selectionCurrent = _cursorPosition;
            _dragOrigins.Clear();
            CaptureCanvas();
            Redraw();
            return;
        }

        var shiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (shiftHeld)
        {
            if (!_selectedComponentIds.Add(hit.Id))
            {
                _selectedComponentIds.Remove(hit.Id);
                _selected = _project.Components.LastOrDefault(c => _selectedComponentIds.Contains(c.Id));
                RefreshSelectedStatus();
                Redraw();
                return;
            }
        }
        else if (!_selectedComponentIds.Contains(hit.Id))
        {
            _selectedComponentIds.Clear();
            _selectedComponentIds.Add(hit.Id);
        }
        _selected = hit;
        SchematicCanvas.Focus();
        _dragStart = _cursorPosition;
        _dragOrigins.Clear();
        foreach (var selectedComponent in _project.Components.Where(c => _selectedComponentIds.Contains(c.Id)))
            _dragOrigins[selectedComponent.Id] = new Point(selectedComponent.X, selectedComponent.Y);

        _wireDragOrigins.Clear();
        foreach (var wire in _project.Wires.Where(w =>
            _selectedComponentIds.Contains(w.StartComponentId) ||
            _selectedComponentIds.Contains(w.EndComponentId)))
        {
            _wireDragOrigins[wire.Id] = (wire.Waypoints ?? new List<WireWaypoint>())
                .Select(p => new Point(p.X, p.Y)).ToList();
        }

        _dragging = true;
        _dragThresholdPassed = false;
        _dragUndoSaved = false;
        CaptureCanvas();
        RefreshSelectedStatus();
        Redraw();
    }

    private void FinishDrawingShape(Point endPt)
    {
        if (_drawingShapeStart is not Point startPt || _placingKind is not ComponentKind kind) return;

        var dist = Len(endPt - startPt);
        if (dist < 4) return;

        if (kind == ComponentKind.DrawLine)
        {
            var existingPoly = _activePolylineId is Guid activeId
                ? _project.Components.FirstOrDefault(c => c.Id == activeId && c.Kind == ComponentKind.DrawLine)
                : null;

            if (existingPoly is not null)
            {
                var pts = GetPolylineWorldPoints(existingPoly);
                if (Len(endPt - pts[^1]) < 4) return;
                PushUndoState();
                pts.Add(endPt);
                SetPolylineWorldPoints(existingPoly, pts);

                _drawingShapeStart = endPt;
                CaptureCanvas();
                _selected = existingPoly;
                _selectedComponentIds.Clear();
                _selectedComponentIds.Add(existingPoly.Id);
                Redraw();
                StatusText.Text = L("Tool_Line_Continue");
                return;
            }

            var poly = new ComponentModel { Kind = ComponentKind.DrawLine, Tag = "" };
            SetPolylineWorldPoints(poly, new[] { startPt, endPt });
            PushUndoState();
            _project.Components.Add(poly);

            _lineChainActive = true;
            _lineChainFirstPoint = startPt;
            _activePolylineId = poly.Id;
            _drawingShapeStart = endPt;
            CaptureCanvas();

            _selected = poly;
            _selectedComponentIds.Clear();
            _selectedComponentIds.Add(poly.Id);
            Redraw();
            StatusText.Text = L("Tool_Line_Continue");
            return;
        }

        var shape = new ComponentModel
        {
            Kind = kind,
            Tag = "",
            X = (startPt.X + endPt.X) / 2.0,
            Y = (startPt.Y + endPt.Y) / 2.0,
            CustomWidth = Math.Max(15, Math.Abs(endPt.X - startPt.X)),
            CustomHeight = Math.Max(15, Math.Abs(endPt.Y - startPt.Y))
        };

        PushUndoState();
        _project.Components.Add(shape);

        ClearLineChain();
        _drawingShapeStart = null;
        ReleaseCapture();

        _selected = shape;
        _selectedComponentIds.Clear();
        _selectedComponentIds.Add(shape.Id);
        Redraw();
        StatusText.Text = L("Placed_Single", FriendlyName(kind));
    }
private async void EditTimerComponent(ComponentModel timer)
    {
        var editor = new Window
        {
            Title = L("Timer_Edit_Title"), Width = 330, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false
        };
        var panel = new StackPanel { Margin = new Thickness(14), Spacing = 6 };
        var tagInput = new TextBox { Text = timer.Tag };
        panel.Children.Add(new TextBlock { Text = L("Edit_Tag_Prompt") });
        panel.Children.Add(tagInput);

        CheckBox? tonCheck = null;
        TextBox? onInput = null;
        if (timer.Kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOnOffDelay)
        {
            onInput = new TextBox { Text = timer.DelayOnSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) };
            if (timer.Kind == ComponentKind.TimerOnOffDelay)
            {
                tonCheck = new CheckBox { Content = "TON", IsChecked = timer.EnableTon, Margin = new Thickness(0, 6, 0, 0) };
                onInput.IsEnabled = timer.EnableTon;
                tonCheck.IsCheckedChanged += (_, _) => onInput.IsEnabled = tonCheck.IsChecked == true;
                panel.Children.Add(tonCheck);
            }
            panel.Children.Add(new TextBlock { Text = L("Timer_Delay_On"), Margin = new Thickness(0, timer.Kind == ComponentKind.TimerOnOffDelay ? 0 : 6, 0, 0) });
            panel.Children.Add(onInput);
        }

        CheckBox? tofCheck = null;
        TextBox? offInput = null;
        if (timer.Kind is ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay)
        {
            offInput = new TextBox { Text = timer.DelayOffSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) };
            if (timer.Kind == ComponentKind.TimerOnOffDelay)
            {
                tofCheck = new CheckBox { Content = "TOF", IsChecked = timer.EnableTof, Margin = new Thickness(0, 6, 0, 0) };
                offInput.IsEnabled = timer.EnableTof;
                tofCheck.IsCheckedChanged += (_, _) => offInput.IsEnabled = tofCheck.IsChecked == true;
                panel.Children.Add(tofCheck);
            }
            panel.Children.Add(new TextBlock { Text = L("Timer_Delay_Off"), Margin = new Thickness(0, timer.Kind == ComponentKind.TimerOnOffDelay ? 0 : 6, 0, 0) });
            panel.Children.Add(offInput);
        }

        var save = new Button
        {
            Content = L("Save_Action"), IsDefault = true, Width = 100,
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        save.Click += (_, _) =>
        {
            PushUndoState();
            if (!string.IsNullOrWhiteSpace(tagInput.Text))
                timer.Tag = tagInput.Text.Trim();
            if (tonCheck is not null)
                timer.EnableTon = tonCheck.IsChecked == true;
            if (tofCheck is not null)
                timer.EnableTof = tofCheck.IsChecked == true;
            if (onInput is not null && double.TryParse(onInput.Text?.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var onSec))
                timer.DelayOnSeconds = Math.Clamp(onSec, 0, 3600);
            if (offInput is not null && double.TryParse(offInput.Text?.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var offSec))
                timer.DelayOffSeconds = Math.Clamp(offSec, 0, 3600);
            Redraw();
            editor.Close(true);
        };
        panel.Children.Add(save);
        editor.Content = panel;
        editor.Opened += (_, _) => { (onInput ?? offInput ?? tagInput).Focus(); (onInput ?? offInput ?? tagInput).SelectAll(); };
        await editor.ShowDialog(this);
    }

    private async void EditComponentTag(ComponentModel component)
    {
        var editor = new Window
        {
            Title = L("Edit_Tag_Title"), Width = 300, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false
        };
        var panel = new StackPanel { Margin = new Thickness(12) };
        var input = new TextBox { Text = component.Tag, Margin = new Thickness(0, 0, 0, 10), MinWidth = 250 };
        var save = new Button { Content = L("Save_Action"), IsDefault = true, Width = 90, HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Center };
        save.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) { PushUndoState(); component.Tag = input.Text.Trim(); Redraw(); } editor.Close(true); };
        panel.Children.Add(new TextBlock { Text = L("Edit_Tag_Prompt") }); panel.Children.Add(input); panel.Children.Add(save); editor.Content = panel;
        editor.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        await editor.ShowDialog(this);
    }

    private void LockWireCorner(Point cursor)
    {
        if (_wireStart is null) return;
        var startComponent = _project.Components.FirstOrDefault(c => c.Id == _wireStart.Value.ComponentId);
        if (startComponent is null) return;

        var anchor = _wireWaypoints.Count > 0
            ? new Point(_wireWaypoints[^1].X, _wireWaypoints[^1].Y)
            : TerminalPosition(startComponent, _wireStart.Value.TerminalId);
        var target = new Point(Snap(cursor.X), Snap(cursor.Y));
        var segment = BuildWirePath(anchor, target, null, _wirePreviewHorizFirst);
        foreach (var point in segment.Skip(1))
        {
            if (_wireWaypoints.Count == 0 ||
                Math.Abs(_wireWaypoints[^1].X - point.X) > 0.5 ||
                Math.Abs(_wireWaypoints[^1].Y - point.Y) > 0.5)
            {
                _wireWaypoints.Add(point);
            }
        }
        _wirePreviewHorizFirst = null;
    }

    private void InteractWithComponent(ComponentModel c)
    {
        switch (c.Kind)
        {
            case ComponentKind.LimitSwitchNO:
            case ComponentKind.LimitSwitchNC:
                _simulator.ToggleContactSwitch(c.Id, _project);
                StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
                break;
            case ComponentKind.PushButtonNO:
            case ComponentKind.PushButtonNC:
            case ComponentKind.PushButtonNO_NC:
            case ComponentKind.PushButtonCon:
                _pressedButtonId = c.Id;
                _simulator.SetButtonsByTag(c.Id, true, _project);
                CaptureCanvas();
                StatusText.Text = L("Button_Pressed_Tip", c.Tag);
                break;
            case ComponentKind.ToggleSwitchNO:
            case ComponentKind.ToggleSwitchNC:
            case ComponentKind.ToggleSwitchNO_NC:
            case ComponentKind.ToggleSwitchCon:
            case ComponentKind.CrossoverSwitch:
                _simulator.ToggleContactSwitch(c.Id, _project);
                StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
                break;
            case ComponentKind.Fuse:
            _simulator.ToggleFuse(c.Id, _project);
            StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
            break;
            case ComponentKind.CircuitBreaker:
            case ComponentKind.DifferentialBreaker:
            case ComponentKind.Breaker1P: case ComponentKind.Breaker1PN: case ComponentKind.Breaker2P: case ComponentKind.BreakerUnifilar:
            case ComponentKind.Breaker3P: case ComponentKind.Breaker3PN: case ComponentKind.Rcd1PN:
            case ComponentKind.Rcd3PN:
                _simulator.ToggleProtectiveGroup(c.Id, _project);
                StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
                break;
            case ComponentKind.OverloadNC:
                _simulator.ToggleOverloadGroup(c.Id, _project);
                StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
                break;
            case ComponentKind.ThermalRelay:
                _simulator.ToggleThermalRelayGroup(c.Id, _project);
                StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
                break;
            case ComponentKind.AcSupply:
            case ComponentKind.Supply24V:
                _simulator.ToggleSource(c.Id, _project);
                StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
                break;
            case ComponentKind.AuxContactNO:
            case ComponentKind.AuxContactNC:
                StatusText.Text = L("Contact_Controlled_Tip", c.Tag, _simulator.GetState(c.Id));
                break;
            case ComponentKind.Coil:
            case ComponentKind.TimerOnDelay:
            case ComponentKind.TimerOffDelay:
            case ComponentKind.TimerOnOffDelay:
            case ComponentKind.Lamp:
            case ComponentKind.BlinkingLamp:
            case ComponentKind.Motor:
            case ComponentKind.DcMotor:
            case ComponentKind.AcMotor:
            case ComponentKind.AcMotor1P:
            case ComponentKind.AcMotorStarDelta:
                StatusText.Text = L("Load_Controlled_Tip", c.Tag, _simulator.GetState(c.Id));
                break;
            default:
                StatusText.Text = $"{c.Tag}: {_simulator.GetState(c.Id)}";
                break;
        }
        CheckAndNotifyShortCircuit();
        Redraw();
    }

    private void Canvas_PointerMoved(object? sender, PointerEventArgs e)
    {
        _pointer = e.Pointer;
        _cursorPosition = GetWorldPosition(e);
        CursorCoordsText.Text = $"X: {Snap(_cursorPosition.X):0}  Y: {Snap(_cursorPosition.Y):0}";
        CursorHint.IsVisible = false;

        if (!_simulator.IsRunning && _wireMode && _wireStart is TerminalRef wireOrigin)
        {
            var startComp = _project.Components.FirstOrDefault(c => c.Id == wireOrigin.ComponentId);
            if (startComp is not null)
            {
                var anchor = _wireWaypoints.Count > 0
                    ? _wireWaypoints[^1]
                    : TerminalPosition(startComp, wireOrigin.TerminalId);
                var dx = Math.Abs(_cursorPosition.X - anchor.X);
                var dy = Math.Abs(_cursorPosition.Y - anchor.Y);

                // Если оттянул кабель обратно к стартовой точке — сбрасываем, чтобы можно было потянуть в другую сторону
                if (dx < 8 && dy < 8)
                {
                    _wirePreviewHorizFirst = null;
                }
                else if (_wirePreviewHorizFirst is null && (dx >= 10 || dy >= 10))
                {
                    // Фиксируем направление первого колена (вертикально вверх/вниз или горизонтально влево/вправо)
                    _wirePreviewHorizFirst = dx >= dy;
                }
            }
        }

        // Переподключение провода
        if (!_simulator.IsRunning && IsLeft(e) && _reconnectingWireId is not null)
        {
            _hoverTerminal = FindNearestTerminal(_cursorPosition, Math.Clamp(10.0 / _zoom, 5.0, 14.0));
            RedrawOverlay();
            return;
        }

        // Жёсткое перемещение участка провода: горизонтальный участок двигается
        // только по вертикали, вертикальный — только по горизонтали. Кабель остаётся
        // ломаной с прям углами и не превращается в произвольную кривую.
        if (!_simulator.IsRunning && IsLeft(e) && _movingWireId is Guid movingWire &&
            _wireMoveOriginalPath is { Count: > 1 } originalPath)
        {
            if (!_wireMoveThresholdPassed)
            {
                if (Len(_cursorPosition - _wireMoveStart) < 5) return;
                _wireMoveThresholdPassed = true;
            }
            if (!_wireMoveUndoSaved && Len(_cursorPosition - _wireMoveStart) > 1)
            {
                PushUndoState();
                _wireMoveUndoSaved = true;
            }
            var route = originalPath.ToList();
            var i = Math.Clamp(_movingWireSegment, 0, route.Count - 2);
            var a = originalPath[i]; var b = originalPath[i + 1];
            var horizontal = Math.Abs(a.Y - b.Y) <= Math.Abs(a.X - b.X);
            var coordinate = Snap(horizontal
                ? originalPath[i].Y + _cursorPosition.Y - _wireMoveStart.Y
                : originalPath[i].X + _cursorPosition.X - _wireMoveStart.X);
            if (route.Count == 2)
            {
                route = horizontal
                    ? new List<Point> { originalPath[0], new(originalPath[0].X, coordinate), new(originalPath[1].X, coordinate), originalPath[1] }
                    : new List<Point> { originalPath[0], new(coordinate, originalPath[0].Y), new(coordinate, originalPath[1].Y), originalPath[1] };
            }
            else if (horizontal && i == 0)
            {
                route[1] = new Point(route[1].X, coordinate); route.Insert(1, new Point(route[0].X, coordinate));
            }
            else if (horizontal && i == route.Count - 2)
            {
                route[^2] = new Point(route[^2].X, coordinate); route.Insert(route.Count - 1, new Point(route[^1].X, coordinate));
            }
            else if (horizontal) { route[i] = new Point(route[i].X, coordinate); route[i + 1] = new Point(route[i + 1].X, coordinate); }
            else if (i == 0)
            {
                route[1] = new Point(coordinate, route[1].Y); route.Insert(1, new Point(coordinate, route[0].Y));
            }
            else if (i == route.Count - 2)
            {
                route[^2] = new Point(coordinate, route[^2].Y); route.Insert(route.Count - 1, new Point(coordinate, route[^1].Y));
            }
            else { route[i] = new Point(coordinate, route[i].Y); route[i + 1] = new Point(coordinate, route[i + 1].Y); }
            for (var j = route.Count - 2; j > 0; j--)
                if ((Math.Abs(route[j - 1].X - route[j].X) < 0.5 && Math.Abs(route[j].X - route[j + 1].X) < 0.5) ||
                    (Math.Abs(route[j - 1].Y - route[j].Y) < 0.5 && Math.Abs(route[j].Y - route[j + 1].Y) < 0.5)) route.RemoveAt(j);
            var wire = _project.Wires.FirstOrDefault(w => w.Id == movingWire);
            if (wire is not null)
            {
                wire.Waypoints = route.Skip(1).Take(Math.Max(0, route.Count - 2)).Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();
                _manualWireRoutes.Add(wire.Id);
            }
            Redraw();
            return;
        }

        // Изменение размера текста
        if (!_simulator.IsRunning && IsLeft(e) && _resizingTextId is Guid textId)
        {
            var note = _project.Components.FirstOrDefault(c => c.Id == textId);
            if (note is not null)
            {
                var deltaX = _cursorPosition.X - _resizingTextStartPt.X;
                note.FontSize = Math.Clamp(_resizingTextStartFontSize + deltaX * 0.12, 6, 96);
                Redraw();
            }
            return;
        }

        // Изменение размера линии / вершины ломаной
        if (!_simulator.IsRunning && IsLeft(e) && _resizingLineId is Guid lineId)
        {
            var line = _project.Components.FirstOrDefault(c => c.Id == lineId);
            if (line is not null)
            {
                var movedPt = new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
                if (line.LinePoints is { Count: >= 2 } &&
                    _resizingLineVertexIndex >= 0 && _resizingLineVertexIndex < line.LinePoints.Count)
                {
                    var worldPts = GetPolylineWorldPoints(line);
                    var isClosedLoop = worldPts.Count >= 3 && Len(worldPts[0] - worldPts[^1]) < 0.5;
                    worldPts[_resizingLineVertexIndex] = movedPt;
                    if (isClosedLoop && (_resizingLineVertexIndex == 0 || _resizingLineVertexIndex == worldPts.Count - 1))
                    {
                        worldPts[0] = movedPt;
                        worldPts[^1] = movedPt;
                    }
                    SetPolylineWorldPoints(line, worldPts);
                }
                else
                {
                    var (ls, le) = GetDrawLineEndpoints(line);
                    var fixedPt = _resizingLineStart ? le : ls;
                    var dist = Len(movedPt - fixedPt);
                    if (dist >= 10)
                    {
                        line.X = (fixedPt.X + movedPt.X) / 2.0;
                        line.Y = (fixedPt.Y + movedPt.Y) / 2.0;
                        line.CustomWidth = dist;
                        var p1 = _resizingLineStart ? movedPt : fixedPt;
                        var p2 = _resizingLineStart ? fixedPt : movedPt;
                        var exactAngle = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X) * 180.0 / Math.PI;
                        line.LineAngle = exactAngle;
                        line.Rotation = (int)Math.Round(exactAngle);
                    }
                }
                Redraw();
            }
            return;
        }

        // Изменение размера прямоугольника/эллипса
        if (!_simulator.IsRunning && IsLeft(e) && _resizingBoxId is Guid boxId)
        {
            var box = _project.Components.FirstOrDefault(c => c.Id == boxId);
            if (box is not null)
            {
                var cur = new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
                if (box.Kind == ComponentKind.DrawEllipse)
                {
                    var startW = _resizingBoxStartWidth > 0 ? _resizingBoxStartWidth : 70;
                    var startH = _resizingBoxStartHeight > 0 ? _resizingBoxStartHeight : 50;

                    if (_resizingCornerIndex == 20) // Растяжение с сохранением площади (Y игнорируется)
                    {
                        var dx = _cursorPosition.X - _resizingStartCursor.X;
                        var factor = Math.Clamp(Math.Exp(dx / 120.0), 0.1, 10.0);
                        box.CustomWidth = startW * factor;
                        box.CustomHeight = startH / factor;
                    }
                    else if (_resizingCornerIndex is >= 10 and <= 13) // Углы: пропорционально от центра
                    {
                        var center = new Point(box.X, box.Y);
                        var startDist = Math.Max(1.0, Math.Sqrt(Math.Pow(startW / 2.0, 2) + Math.Pow(startH / 2.0, 2)));
                        var curDist = Len(_cursorPosition - center);
                        var minScale = Math.Max(0.1, 10.0 / Math.Min(startW, startH));
                        var scale = Math.Clamp(curDist / startDist, minScale, 10.0);
                        box.CustomWidth = startW * scale;
                        box.CustomHeight = startH * scale;
                    }
                }
                else // Прямоугольник
                {
                    box.CustomWidth = Math.Max(10, Math.Abs(cur.X - _resizingBoxAnchor.X));
                    box.CustomHeight = Math.Max(10, Math.Abs(cur.Y - _resizingBoxAnchor.Y));
                    box.X = (_resizingBoxAnchor.X + cur.X) / 2.0;
                    box.Y = (_resizingBoxAnchor.Y + cur.Y) / 2.0;
                }
                Redraw();
            }
            return;
        }

        // Динамическое растягивание фигуры за курсором при рисовании
        if (_drawingShapeStart is not null)
        {
            RedrawOverlay();
            return;
        }

        // Рамка выделения зоны (ТЕПЕРЬ РАБОТАЕТ БЕЗОТКАЗНО!)
        if (_selectingArea && !_simulator.IsRunning && IsLeft(e))
        {
            _selectionCurrent = _cursorPosition;
            RedrawOverlay();
            return;
        }

        if (_dragging && !_simulator.IsRunning && IsLeft(e))
        {
            var delta = _cursorPosition - _dragStart;
            if (!_dragThresholdPassed)
            {
                if (Len(delta) < 5) return;
                _dragThresholdPassed = true;
            }
            if (!_dragUndoSaved && Len(delta) > 1)
            {
                PushUndoState();
                _dragUndoSaved = true;
            }

            var snappedDx = Snap(delta.X);
            var snappedDy = Snap(delta.Y);

            foreach (var origin in _dragOrigins)
            {
                var component = _project.Components.FirstOrDefault(c => c.Id == origin.Key);
                if (component is null) continue;
                component.X = origin.Value.X + snappedDx;
                component.Y = origin.Value.Y + snappedDy;
            }

            foreach (var routeOrigin in _wireDragOrigins)
            {
                var wire = _project.Wires.FirstOrDefault(w => w.Id == routeOrigin.Key);
                if (wire is null) continue;
                var startMoves = _dragOrigins.ContainsKey(wire.StartComponentId);
                var endMoves = _dragOrigins.ContainsKey(wire.EndComponentId);
                wire.Waypoints = routeOrigin.Value.Select((point, index) =>
                {
                    var followsMovedEnd = (startMoves && (endMoves || index == 0)) ||
                                          (endMoves && !startMoves && index == routeOrigin.Value.Count - 1);
                    return new WireWaypoint
                    {
                        X = followsMovedEnd ? point.X + snappedDx : point.X,
                        Y = followsMovedEnd ? point.Y + snappedDy : point.Y
                    };
                }).ToList();
            }
            if (_dragOrigins.Count == 1)
            {
                var moved = _project.Components.FirstOrDefault(c => _dragOrigins.ContainsKey(c.Id));
                if (moved is not null && !_project.Wires.Any(w => w.StartComponentId == moved.Id || w.EndComponentId == moved.Id))
                {
                    var insertHit = FindWireForInlineInsert(moved.Kind, new Point(moved.X, moved.Y), moved.Rotation);
                    _hoveredInsertWireId = insertHit?.Wire.Id;
                    if (insertHit is { } hit)
                    {
                        moved.X = hit.SnapX;
                        moved.Y = hit.SnapY;
                        moved.Rotation = hit.Rotation;
                    }
                }
                else _hoveredInsertWireId = null;
            }
            else _hoveredInsertWireId = null;
            Redraw();
            return;
        }

        var prevHover = _hoverTerminal;
        _hoverTerminal = (!_simulator.IsRunning || _probeMode)
            ? FindNearestTerminal(_cursorPosition, Math.Clamp(6.0 / _zoom, 3.5, 8.5))
            : null;
        var prevInsertWire = _hoveredInsertWireId;
        _hoveredInsertWireId = !_simulator.IsRunning && _placingKind is ComponentKind pk
            ? FindWireForInlineInsert(pk, _cursorPosition, _placingRotation)?.Wire.Id
            : null;

        // Подсказка над курсором: + на клемме, ↕/↔ на кабеле. Сам курсор при этом не подменяем.
        if (!_simulator.IsRunning && !_dragging && !_panning && !_selectingArea &&
            _movingWireId is null && _reconnectingWireId is null && _placingKind is null && !_wireMode)
        {
            Cursor = new Cursor(_handMode || _spacePanning ? StandardCursorType.Hand : StandardCursorType.Arrow);

            string? hint = null;
            if (_hoverTerminal is not null)
            {
                hint = "+";
            }
            else if (HitWireSegment(_cursorPosition) is { } segHit)
            {
                var w = _project.Wires.FirstOrDefault(x => x.Id == segHit.WireId);
                var sc = w is null ? null : _project.Components.FirstOrDefault(c => c.Id == w.StartComponentId);
                var ec = w is null ? null : _project.Components.FirstOrDefault(c => c.Id == w.EndComponentId);
                var p = w is not null && sc is not null && ec is not null
                    ? BuildWirePath(TerminalPosition(sc, w.StartTerminalId), TerminalPosition(ec, w.EndTerminalId), w.Waypoints?.Select(pt => new Point(pt.X, pt.Y)))
                    : null;
                if (p is { Count: >= 2 })
                {
                    var idx = Math.Clamp(segHit.Segment, 0, p.Count - 2);
                    var horizontal = Math.Abs(p[idx].Y - p[idx + 1].Y) <= Math.Abs(p[idx].X - p[idx + 1].X);
                    hint = horizontal ? "↕" : "↔";
                }
            }

            if (hint is not null)
            {
                var viewportPos = e.GetPosition(Viewport);
                var hintX = Math.Max(0, Math.Min(viewportPos.X + 2, Math.Max(0, Viewport.Bounds.Width - 22)));
                var hintY = Math.Max(0, viewportPos.Y - 22);
                CursorHintText.Text = hint;
                CursorHint.Margin = new Thickness(hintX, hintY, 0, 0);
                CursorHint.IsVisible = true;
            }
        }

        if (_dragging || _movingWireId is not null || _isPlacingPaste)
        {
            Redraw();
        }
        else if (_selectingArea || _placingKind is not null || _wireMode || _probeMode ||
                 prevHover != _hoverTerminal || prevInsertWire != _hoveredInsertWireId)
        {
            RedrawOverlay();
        }

        // Обычный hover-пробник отключён: напряжение показывается только в режиме щупов.
        if (!_probeMode)
        {
            ResetVoltageProbe();
            _voltageProbeActive = false;
        }
    }

    private void Canvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pointer = e.Pointer;
        if (_panning && e.InitialPressMouseButton == MouseButton.Left)
        {
            _panning = false;
            ReleaseCapture();
            Cursor = new Cursor(_handMode || _spacePanning ? StandardCursorType.Hand : StandardCursorType.Arrow);
            SaveCameraState();
            e.Handled = true;
            return;
        }
        if (_drawingShapeStart is Point startPt)
        {
            var endPt = new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
            if (Len(endPt - startPt) >= 15)
            {
                FinishDrawingShape(endPt);
                return;
            }
        }

        if (e.InitialPressMouseButton != MouseButton.Left) return;

        if (_resizingBoxId is not null || _resizingTextId is not null)
        {
            _resizingBoxId = null;
            _resizingCornerIndex = -1;
            _resizingTextId = null;
            ReleaseCapture();
            Redraw();
            e.Handled = true;
            return;
        }

        if (_reconnectingWireId is Guid recWireId)
        {
            _reconnectingWireId = null;
            ReleaseCapture();

            var wire = _project.Wires.FirstOrDefault(w => w.Id == recWireId);
            var target = FindNearestTerminal(GetWorldPosition(e), Math.Clamp(14.0 / _zoom, 6.0, 20.0));
            if (wire is not null && target is { } newTerm)
            {
                var fixedCompId = _reconnectingStartEnd ? wire.EndComponentId : wire.StartComponentId;
                var fixedTermId = _reconnectingStartEnd ? wire.EndTerminalId : wire.StartTerminalId;

                // Нельзя подключать оба конца к одной и той же клемме
                if (!(fixedCompId == newTerm.ComponentId && fixedTermId == newTerm.TerminalId))
                {
                    var fixedComp = _project.Components.FirstOrDefault(c => c.Id == fixedCompId);
                    var newComp = _project.Components.FirstOrDefault(c => c.Id == newTerm.ComponentId);
                    if (fixedComp is not null && newComp is not null)
                    {
                        PushUndoState();
                        if (_reconnectingStartEnd)
                        {
                            wire.StartComponentId = newTerm.ComponentId;
                            wire.StartTerminalId = newTerm.TerminalId;
                        }
                        else
                        {
                            wire.EndComponentId = newTerm.ComponentId;
                            wire.EndTerminalId = newTerm.TerminalId;
                        }

                        var pA = TerminalPosition(
                            _project.Components.First(c => c.Id == wire.StartComponentId),
                            wire.StartTerminalId);
                        var pB = TerminalPosition(
                            _project.Components.First(c => c.Id == wire.EndComponentId),
                            wire.EndTerminalId);
                        var path = BuildWirePathAvoidingElements(pA, pB, wire.StartComponentId, wire.EndComponentId, wire.Id);
                        wire.Waypoints = path.Skip(1).Take(Math.Max(0, path.Count - 2))
                            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();

                        PruneOrphanWireJunctions();
                        StatusText.Text = L("Wire_Reconnected");
                    }
                }
            }

            _hoverTerminal = null;
            Redraw();
            return;
        }
        if (_resizingLineId is not null)
        {
            _resizingBoxId = null;
            _resizingLineId = null;
            _resizingLineVertexIndex = -1;
            ReleaseCapture();
            Redraw();
            return;
        }

        if (_movingWireId is not null)
        {
            _movingWireId = null;
            _wireMoveOriginalPath = null;
            _wireMoveUndoSaved = false;
            _wireMoveThresholdPassed = false;
            ReleaseCapture();
            Redraw();
            return;
        }

        // 3. Завершение прокладки нового провода
        if (_wireMode && _wireStart is not null)
        {
            var worldPos = GetWorldPosition(e);

            // Отпускание ЛКМ значимо только для протяжки, начатой на стартовой клемме.
            // В режиме клик-клик (старт уже был отпущен) клик по пустому месту — это
            // замок угла, и отпускание не должно завершать/перехватывать провод.
            if (_terminalPressPosition is Point pressPt)
            {
                // Просто короткий клик по стартовой клемме — остаёмся в режиме клик-клик.
                if (Len(worldPos - pressPt) < 6.0)
                {
                    _terminalPressPosition = null;
                    ReleaseCapture();
                    Redraw();
                    return;
                }

                var target = FindNearestTerminal(worldPos, Math.Clamp(8 / _zoom, 3.5, 12));
                if (target is not null && !(target.Value.ComponentId == _wireStart.Value.ComponentId && target.Value.TerminalId == _wireStart.Value.TerminalId))
                {
                    var a = _project.Components.FirstOrDefault(c => c.Id == _wireStart.Value.ComponentId);
                    var b = _project.Components.FirstOrDefault(c => c.Id == target.Value.ComponentId);
                    if (a is not null && b is not null)
                    {
                        PushUndoState();
                        var wireStartPt = TerminalPosition(a, _wireStart.Value.TerminalId);
                        var wireEndPt = TerminalPosition(b, target.Value.TerminalId);
                        var path = BuildWirePath(wireStartPt, wireEndPt, _wireWaypoints, _wirePreviewHorizFirst);
                        _project.Wires.Add(new WireModel
                        {
                            StartComponentId = a.Id, StartTerminalId = _wireStart.Value.TerminalId,
                            EndComponentId = b.Id, EndTerminalId = target.Value.TerminalId,
                            ColorKey = _selectedWireColorKey,
                            Waypoints = path.Skip(1).Take(Math.Max(0, path.Count - 2)).Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList()
                        });
                        CancelWireDraft();
                        StatusText.Text = L("Wire_Routed");
                        ReleaseCapture();
                        Redraw();
                        return;
                    }
                }

                // Прикрепление к другому проводу в месте отпускания ЛКМ
                var hitWireId = HitWire(worldPos);
                if (hitWireId is Guid attachWireId)
                {
                    ConnectWireToWire(attachWireId, worldPos);
                    _wirePreviewHorizFirst = null;
                    _hoverTerminal = null;
                    ReleaseCapture();
                    Redraw();
                    return;
                }

                // Тянули провод от клеммы и бросили в пустоту — отменяем.
                CancelWireDraft();
                _terminalPressPosition = null;
            }

            ReleaseCapture();
            Redraw();
            return;
        }

        // 4. Завершение рамки выделения
        if (_selectingArea)
        {
            _selectionCurrent = GetWorldPosition(e);
            _selectingArea = false;
            ReleaseCapture();

            var selectionRect = new Rect(
                new Point(Math.Min(_selectionStart.X, _selectionCurrent.X), Math.Min(_selectionStart.Y, _selectionCurrent.Y)),
                new Point(Math.Max(_selectionStart.X, _selectionCurrent.X), Math.Max(_selectionStart.Y, _selectionCurrent.Y)));
            if (selectionRect.Width >= 4 || selectionRect.Height >= 4)
            {
                foreach (var component in _project.Components)
                {
                    if (selectionRect.Contains(new Point(component.X, component.Y)))
                        _selectedComponentIds.Add(component.Id);
                }
            }

            _selected = _project.Components.LastOrDefault(c => _selectedComponentIds.Contains(c.Id));
            _dragOrigins.Clear();
            if (_selectedComponentIds.Count == 0)
                StatusText.Text = L("Selection_Cleared");
            else
                StatusText.Text = L("Selection_Count", _selectedComponentIds.Count);
            Redraw();
        }

        if (_dragging && _hoveredInsertWireId is Guid targetWireId && _dragOrigins.Count == 1)
        {
            var moved = _project.Components.FirstOrDefault(c => _dragOrigins.ContainsKey(c.Id));
            if (moved is not null && !_project.Wires.Any(w => w.StartComponentId == moved.Id || w.EndComponentId == moved.Id))
            {
                var insertHit = FindWireForInlineInsert(moved.Kind, new Point(moved.X, moved.Y), moved.Rotation);
                if (insertHit is { } hit && hit.Wire.Id == targetWireId)
                {
                    if (!_dragUndoSaved) PushUndoState();
                    moved.X = hit.SnapX;
                    moved.Y = hit.SnapY;
                    moved.Rotation = hit.Rotation;
                    SplitWireWithComponent(hit.Wire, hit.SegmentIndex, hit.Path, moved);
                    StatusText.Text = L("Wire_Split_Inserted", moved.Tag);
                }
            }
        }
        else if (_dragging && _dragOrigins.Count > 0)
        {
            var forceReroute = e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            // При групповом перетаскивании провода уже сдвинуты вместе со схемой (snappedDx/snappedDy) — пересчёт не нужен.
            // Для одиночного элемента оставляем авто-перестройку только при явном запросе (Alt/Shift).
            if (_dragOrigins.Count == 1 && forceReroute)
                RerouteWiresForComponents(_dragOrigins.Keys, force: true);
        }
        _hoveredInsertWireId = null;

        _dragging = false;
        _dragThresholdPassed = false;
        _dragUndoSaved = false;
        _dragOrigins.Clear();
        _wireDragOrigins.Clear();
        if (!_panning)
            ReleaseCapture();

        if (_pressedButtonId is Guid id)
        {
            _simulator.SetButtonsByTag(id, false, _project);
            _pressedButtonId = null;
            ReleaseCapture();
            Redraw();
            StatusText.Text = _simulator.Message;
            CheckAndNotifyShortCircuit();
        }
        
    }

    private void Canvas_PointerExited(object? sender, PointerEventArgs e)
    {
        CursorHint.IsVisible = false;
        _hoverTerminal = null;
        ResetVoltageProbe();
        if (_voltageProbeActive)
        {
            StatusText.Text = _simulator.Message;
            _voltageProbeActive = false;
        }
        if (_placingKind is null && _wireStart is null) Redraw();
    }

    private void EnsureVoltageProbeVisuals()
    {
        if (_voltageProbeCallout is not null) return;

        _voltageProbeText = new TextBlock
        {
            FontSize = 11,
            Foreground = Brush("#0F172A"),
            TextWrapping = TextWrapping.NoWrap
        };
        _voltageProbeCallout = new Border
        {
            Child = _voltageProbeText,
            Width = 230,
            MinHeight = 26,
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(5),
            Background = Brush("#F8FAFC"),
            BorderBrush = Brush("#2563EB"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            IsVisible = false
        };
        // Добавляем последним ребёнком Grid — так подсказка рисуется поверх всех слоёв.
        Viewport.Children.Add(_voltageProbeCallout);
    }

    private void ResetVoltageProbe()
    {
        _probedTerminal = null;
        if (_voltageProbeCallout is not null) _voltageProbeCallout.IsVisible = false;
    }

    private void UpdateVoltageProbe(Point viewportPos)
    {
        _probeViewportPos = viewportPos;
        if (_probedTerminal is not { } terminal || !_simulator.IsRunning ||
            _voltageProbeCallout is null || _voltageProbeText is null)
        {
            ResetVoltageProbe();
            return;
        }

        var comp = _project.Components.FirstOrDefault(c => c.Id == terminal.ComponentId);
        if (comp is null)
        {
            ResetVoltageProbe();
            return;
        }

        var voltage = _simulator.GetTerminalVoltage(terminal.ComponentId, terminal.TerminalId);
        var name = string.IsNullOrWhiteSpace(comp.Tag) ? FriendlyName(comp.Kind) : comp.Tag;
        _voltageProbeText.Text = FormattableString.Invariant(
            $"{name} [{terminal.TerminalId}]: {voltage:0.0} V");
        _voltageProbeCallout.IsVisible = true;

        var maxX = Math.Max(4, Viewport.Bounds.Width - 234);
        var maxY = Math.Max(4, Viewport.Bounds.Height - 30);
        _voltageProbeCallout.Margin = new Thickness(
            Math.Clamp(viewportPos.X + 14, 4, maxX),
            Math.Clamp(viewportPos.Y + 14, 4, maxY), 0, 0);
    }

    private void ClearTerminalBatch()
    {
        _terminalBatchSource.Clear();
        _terminalBatchTarget.Clear();
        _terminalBatchSourceComponent = null;
        _terminalBatchTargetComponent = null;
        _terminalPressPosition = null;
    }

    private void CancelWireDraft()
    {
        _wireStart = null;
        _wireMode = false;
        _wireWaypoints.Clear();
        _wirePreviewHorizFirst = null;
        _terminalPressPosition = null;
        _hoverTerminal = null;
    }

    private void BeginWireReconnect(WireModel wire, bool reconnectStart)
    {
        _reconnectingWireId = wire.Id;
        _reconnectingStartEnd = reconnectStart;
        _terminalPressPosition = null;
        _hoverTerminal = null;
        CaptureCanvas();
        StatusText.Text = L("Wire_Reconnect_Drag");
        Redraw();
    }

    private void HandleTerminalBatchClick((Guid ComponentId, string TerminalId) terminal)
    {
        if (_terminalBatchSource.Any(t => _project.Components.All(c => c.Id != t.ComponentId)) ||
            _terminalBatchTarget.Any(t => _project.Components.All(c => c.Id != t.ComponentId)))
        {
            ClearTerminalBatch();
        }

        if (_terminalBatchSourceComponent is null)
        {
            _terminalBatchSourceComponent = terminal.ComponentId;
            _terminalBatchSource.Add(terminal);
            StatusText.Text = L("Batch_Start");
            return;
        }

        if (_terminalBatchTargetComponent is null && terminal.ComponentId == _terminalBatchSourceComponent)
        {
            if (!_terminalBatchSource.Contains(terminal)) _terminalBatchSource.Add(terminal);
            StatusText.Text = L("Batch_First_Count", _terminalBatchSource.Count);
            return;
        }

        if (_terminalBatchTargetComponent is null) _terminalBatchTargetComponent = terminal.ComponentId;
        if (terminal.ComponentId != _terminalBatchTargetComponent || _terminalBatchTarget.Contains(terminal)) return;
        _terminalBatchTarget.Add(terminal);

        if (_terminalBatchSource.Count == 1 || _terminalBatchTarget.Count >= _terminalBatchSource.Count)
        {
            PushUndoState();
            var pairs = MatchTerminalGroups(_terminalBatchSource, _terminalBatchTarget);
            foreach (var (source, target) in pairs)
            {
                var a = _project.Components.FirstOrDefault(c => c.Id == source.ComponentId);
                var b = _project.Components.FirstOrDefault(c => c.Id == target.ComponentId);
                if (a is null || b is null) continue;
                var path = BuildWirePathAvoidingElements(TerminalPosition(a, source.TerminalId), TerminalPosition(b, target.TerminalId), a.Id, b.Id);
                _project.Wires.Add(new WireModel
                {
                    StartComponentId = a.Id, StartTerminalId = source.TerminalId,
                    EndComponentId = b.Id, EndTerminalId = target.TerminalId,
                    ColorKey = _selectedWireColorKey,
                    Waypoints = path.Skip(1).Take(Math.Max(0, path.Count - 2)).Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList()
                });
            }
            StatusText.Text = L("Batch_Wired_Count", Math.Min(_terminalBatchSource.Count, _terminalBatchTarget.Count));
            ClearTerminalBatch();
            return;
        }
        StatusText.Text = L("Batch_Second_Progress", _terminalBatchTarget.Count, _terminalBatchSource.Count);
    }

    private List<((Guid ComponentId, string TerminalId) Source, (Guid ComponentId, string TerminalId) Target)> MatchTerminalGroups(
        IReadOnlyList<(Guid ComponentId, string TerminalId)> sourceInput,
        IReadOnlyList<(Guid ComponentId, string TerminalId)> targetInput)
    {
        var source = sourceInput
            .Select(t => (Terminal: t, Comp: _project.Components.FirstOrDefault(c => c.Id == t.ComponentId)))
            .Where(x => x.Comp is not null)
            .Select(x => (x.Terminal, Position: TerminalPosition(x.Comp!, x.Terminal.TerminalId)))
            .OrderBy(x => x.Position.Y).ThenBy(x => x.Position.X).ToArray();
        var targets = targetInput
            .Select(t => (Terminal: t, Comp: _project.Components.FirstOrDefault(c => c.Id == t.ComponentId)))
            .Where(x => x.Comp is not null)
            .Select(x => (x.Terminal, Position: TerminalPosition(x.Comp!, x.Terminal.TerminalId)))
            .OrderBy(x => x.Position.Y).ThenBy(x => x.Position.X).ToArray();

        var count = Math.Min(source.Length, targets.Length);
        if (count == 0) return new();

        var used = new bool[targets.Length];
        var current = new int[count];
        var best = new int[count];
        var bestCost = double.PositiveInfinity;
        void Search(int index, double cost)
        {
            if (index == count)
            {
                if (cost < bestCost) { bestCost = cost; Array.Copy(current, best, count); }
                return;
            }
            for (var j = 0; j < targets.Length; j++)
            {
                if (used[j]) continue;
                var nextCost = cost + Math.Abs(source[index].Position.X - targets[j].Position.X) + Math.Abs(source[index].Position.Y - targets[j].Position.Y);
                if (nextCost >= bestCost) continue;
                used[j] = true; current[index] = j;
                Search(index + 1, nextCost);
                used[j] = false;
            }
        }
        Search(0, 0);
        return Enumerable.Range(0, count).Select(i => (source[i].Terminal, targets[best[i]].Terminal)).ToList();
    }

    private void Canvas_RightDown(PointerPressedEventArgs e)
    {
        var point = GetWorldPosition(e);
        if (!_simulator.IsRunning)
        {
            var junctionRadius = Math.Clamp(12.0 / _zoom, 9.0, 24.0);
            var junction = _project.Components
                .Where(c => c.Kind == ComponentKind.WireJunction && Len(new Point(c.X, c.Y) - point) <= junctionRadius)
                .OrderBy(c => Len(new Point(c.X, c.Y) - point))
                .FirstOrDefault();

            if (junction is not null)
            {
                _selected = junction;
                _selectedComponentIds.Clear();
                _selectedComponentIds.Add(junction.Id);
                _selectedWireId = null;
                Redraw();
                BuildJunctionMenu(junction).Open(SchematicCanvas);
                e.Handled = true;
                return;
            }
        }

        var component = HitComponent(point);
        if (component?.Kind is ComponentKind.Lamp or ComponentKind.BlinkingLamp)
        {
            BuildLampGlowColorMenu(component, point).Open(SchematicCanvas);
            e.Handled = true;
            return;
        }
        if (_simulator.IsRunning)
        {
            if (_probeMode)
            {
                _probeA = null;
                _probeB = null;
                StatusText.Text = "Щупы: выберите первую клемму (красный щуп)";
                Redraw();
                e.Handled = true;
            }
            return;
        }

        var wireId = HitWire(point);
        if (wireId is Guid id)
        {
            var wire = _project.Wires.FirstOrDefault(w => w.Id == id);
            if (wire is not null)
            {
                if (!_selectedWireIds.Contains(id))
                {
                    _selectedWireIds.Clear();
                    foreach (var wid in GetThroughWireChain(id))
                        _selectedWireIds.Add(wid);
                }
                _selectedWireId = id;
                _selected = null;
                _selectedComponentIds.Clear();
                Redraw();
                BuildExistingWireColorMenu(wire, point).Open(SchematicCanvas);
                e.Handled = true;
                return;
            }
        }

        CancelTool();
        e.Handled = true;
    }
   private ContextMenu BuildJunctionMenu(ComponentModel junction)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };

        var deleteItem = new MenuItem { Header = L("Menu_Delete_Junction") };
        deleteItem.Click += (_, _) =>
        {
            if (_simulator.IsRunning) return;

            var attached = _project.Wires
                .Where(w => w.StartComponentId == junction.Id || w.EndComponentId == junction.Id)
                .ToList();

            PushUndoState();

            if (attached.Count >= 2)
            {
                // Находим пару проводов для склейки (при 3+ проводах приоритет у лежащих на одной прямой и одного цвета)
                (WireModel W1, WireModel W2)? bestPair = null;
                double bestScore = double.NegativeInfinity;

                Point NeighborDirection(WireModel w)
                {
                    var isStart = w.StartComponentId == junction.Id;
                    Point neighbor;
                    if (w.Waypoints is { Count: > 0 })
                    {
                        var wp = isStart ? w.Waypoints[0] : w.Waypoints[^1];
                        neighbor = new Point(wp.X, wp.Y);
                    }
                    else
                    {
                        var otherId = isStart ? w.EndComponentId : w.StartComponentId;
                        var otherTerm = isStart ? w.EndTerminalId : w.StartTerminalId;
                        var otherComp = _project.Components.FirstOrDefault(c => c.Id == otherId);
                        neighbor = otherComp is not null ? TerminalPosition(otherComp, otherTerm) : new Point(junction.X, junction.Y);
                    }
                    var dx = neighbor.X - junction.X;
                    var dy = neighbor.Y - junction.Y;
                    var len = Math.Sqrt(dx * dx + dy * dy);
                    return len > 0.01 ? new Point(dx / len, dy / len) : new Point(0, 0);
                }

                for (var i = 0; i < attached.Count; i++)
                {
                    for (var j = i + 1; j < attached.Count; j++)
                    {
                        var a = attached[i];
                        var b = attached[j];
                        var dirA = NeighborDirection(a);
                        var dirB = NeighborDirection(b);
                        // Противоположные направления дают скалярное произведение -1 => score выше
                        var dot = dirA.X * dirB.X + dirA.Y * dirB.Y;
                        var colorBonus = string.Equals(a.ColorKey, b.ColorKey, StringComparison.OrdinalIgnoreCase) ? 0.5 : 0.0;
                        var score = -dot + colorBonus;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestPair = (a, b);
                        }
                    }
                }

                if (bestPair is { } pair)
                {
                    var w1 = pair.W1;
                    var w2 = pair.W2;

                    var (otherStartId, otherStartTerm, w1Points) = w1.EndComponentId == junction.Id
                        ? (w1.StartComponentId, w1.StartTerminalId, (w1.Waypoints ?? new()).Select(p => new Point(p.X, p.Y)).ToList())
                        : (w1.EndComponentId, w1.EndTerminalId, (w1.Waypoints ?? new()).AsEnumerable().Reverse().Select(p => new Point(p.X, p.Y)).ToList());

                    var (otherEndId, otherEndTerm, w2Points) = w2.StartComponentId == junction.Id
                        ? (w2.EndComponentId, w2.EndTerminalId, (w2.Waypoints ?? new()).Select(p => new Point(p.X, p.Y)).ToList())
                        : (w2.StartComponentId, w2.StartTerminalId, (w2.Waypoints ?? new()).AsEnumerable().Reverse().Select(p => new Point(p.X, p.Y)).ToList());

                    var startComp = _project.Components.FirstOrDefault(c => c.Id == otherStartId);
                    var endComp = _project.Components.FirstOrDefault(c => c.Id == otherEndId);

                    if (startComp is not null && endComp is not null &&
                        !(otherStartId == otherEndId && otherStartTerm == otherEndTerm))
                    {
                        var pStart = TerminalPosition(startComp, otherStartTerm);
                        var pEnd = TerminalPosition(endComp, otherEndTerm);
                        var via = new List<Point>();
                        via.AddRange(w1Points);
                        via.Add(new Point(junction.X, junction.Y));
                        via.AddRange(w2Points);

                        var fullPath = BuildWirePath(pStart, pEnd, via);
                        var mergedWaypoints = fullPath.Skip(1).Take(Math.Max(0, fullPath.Count - 2))
                            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();

                        _project.Wires.Add(new WireModel
                        {
                            StartComponentId = otherStartId,
                            StartTerminalId = otherStartTerm,
                            EndComponentId = otherEndId,
                            EndTerminalId = otherEndTerm,
                            ColorKey = w1.ColorKey,
                            Waypoints = mergedWaypoints
                        });
                    }
                }
            }

            _project.Wires.RemoveAll(w => w.StartComponentId == junction.Id || w.EndComponentId == junction.Id);
            _project.Components.Remove(junction);
            PruneOrphanWireJunctions();
            _selected = null;
            _selectedComponentIds.Clear();
            _selectedWireId = null;
            StatusText.Text = attached.Count >= 2 ? L("Junction_Merged") : L("Junction_Deleted");
            menu.Close();
            Redraw();
        };
        menu.Items.Add(deleteItem);

        return menu;
    }
    private ContextMenu BuildExistingWireColorMenu(WireModel wire, Point point)
    {
        var menu = new ContextMenu
        {
            Placement = PlacementMode.Pointer
        };

        var heading = new MenuItem { Header = L("Wire_Color"), IsEnabled = false };
        menu.Items.Add(heading);
        menu.Items.Add(new Separator());

        foreach (var color in WireColors)
        {
            var colorName = L(color.LocKey);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border
            {
                Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0),
                Background = Brush(color.Hex),
                BorderBrush = Brush("#CBD5E1"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3)
            });
            row.Children.Add(new TextBlock { Text = colorName, VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem
            {
                Header = row,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = wire.ColorKey == color.Key
            };
            item.Click += (_, _) =>
            {
                _selectedWireColorKey = color.Key;
                WireColorDot.Fill = Brush(WireColorHex(_selectedWireColorKey));

                if (!_simulator.IsRunning)
                {
                    var targets = _selectedWireIds.Count > 0
                        ? _project.Wires.Where(w => _selectedWireIds.Contains(w.Id)).ToList()
                        : new List<WireModel> { wire };
                    if (targets.All(w => w.Id != wire.Id)) targets.Add(wire);
                    if (targets.Any(w => !string.Equals(w.ColorKey, color.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        PushUndoState();
                        foreach (var w in targets)
                            w.ColorKey = color.Key;
                    }
                    StatusText.Text = L("Wire_Selected_Color_Changed", colorName);
                }
                else
                {
                    StatusText.Text = L("Wire_New_Color", colorName);
                }
                Redraw();
            };
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var deleteWireItem = new MenuItem { Header = L("Menu_Delete_Wire") };
        deleteWireItem.Click += (_, _) =>
        {
            if (_simulator.IsRunning) return;
            PushUndoState();
            _project.Wires.RemoveAll(w => w.Id == wire.Id);
            PruneOrphanWireJunctions();
            _selectedWireId = null;
            _selected = null;
            _selectedComponentIds.Clear();
            StatusText.Text = L("Wire_Deleted");
            menu.Close();
            Redraw();
        };
        menu.Items.Add(deleteWireItem);

        return menu;
    }

    private ContextMenu BuildLampGlowColorMenu(ComponentModel lamp, Point point)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        menu.Items.Add(new MenuItem { Header = L("Glow_Color"), IsEnabled = false });
        menu.Items.Add(new Separator());
        foreach (var color in LampGlowColors)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border
            {
                Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0),
                Background = Brush(color.Hex), BorderBrush = Brush("#CBD5E1"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            });
            row.Children.Add(new TextBlock { Text = L(color.LocKey), VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem { Header = row, ToggleType = MenuItemToggleType.CheckBox, IsChecked = lamp.GlowColorHex == color.Hex };
            item.Click += (_, _) =>
            {
                if (lamp.GlowColorHex == color.Hex) return;
                if (!_simulator.IsRunning) PushUndoState();
                lamp.GlowColorHex = color.Hex;
                menu.Close();
                Redraw();
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    private void Canvas_KeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Key is Key.Delete or Key.Back) && !_simulator.IsRunning) { DeleteSelected(); e.Handled = true; }
        if (e.Key == Key.Escape) { CancelTool(); e.Handled = true; }
    }

    private void Window_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox or ComboBox) return;
        if (e.Key == Key.Space)
        {
            if (!_spacePanning)
            {
                _spacePanning = true;
                UpdateHandToolAppearance();
                Cursor = new Cursor(StandardCursorType.Hand);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.H && e.KeyModifiers == KeyModifiers.None)
        {
            HandTool_Click(null, null!);
            e.Handled = true;
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (ctrl && e.Key == Key.B)
        {
            ToggleLibrary_Click(null, null!);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.S && ctrl)
        {
            _ = SaveProjectAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.C)
        {
            CopySelected();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.V)
        {
            StartPastePlacement();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.X)
        {
            CutSelected();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.D) // Дублирование в 1 клик
        {
            CopySelected();
            StartPastePlacement();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Z && ctrl)
        {
            if (!_simulator.IsRunning) UndoLastAction();
            else StatusText.Text = L("Sim_Stop_Before_Undo");
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Back or Key.Delete)
        {
            if (!_simulator.IsRunning) DeleteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.R)
        {
            if (!_simulator.IsRunning) RotateSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelTool();
            e.Handled = true;
        }
    }

    private ProjectDocument CloneProject(ProjectDocument source)
    {
        return new ProjectDocument
        {

            SchemaVersion = source.SchemaVersion,
            Name = source.Name,
            Components = source.Components.Select(c => new ComponentModel
            {
                CustomWidth = c.CustomWidth,
                CustomHeight = c.CustomHeight,
                FontSize = c.FontSize,
                EnableTon = c.EnableTon,
                EnableTof = c.EnableTof,
                DelayOnSeconds = c.DelayOnSeconds,
                DelayOffSeconds = c.DelayOffSeconds,
                Id = c.Id,
                Kind = c.Kind,
                Tag = c.Tag,
                X = c.X,
                Y = c.Y,
                Phases = c.Phases,
                Voltage = c.Voltage,
                Rotation = c.Rotation,
                LineAngle = c.LineAngle,
                LinePoints = c.LinePoints?.Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList(),
                GlowColorHex = c.GlowColorHex
            }).ToList(),
            Wires = source.Wires.Select(w => new WireModel
            {
                Id = w.Id,
                StartComponentId = w.StartComponentId,
                StartTerminalId = w.StartTerminalId,
                EndComponentId = w.EndComponentId,
                EndTerminalId = w.EndTerminalId,
                ColorKey = w.ColorKey,
                Waypoints = (w.Waypoints ?? new List<WireWaypoint>())
                    .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList()
            }).ToList()
        };
    }

    private void PushUndoState()
    {
        if (_simulator.IsRunning) return;
        _undoStack.Push(CloneProject(_project));
        if (_undoStack.Count > MaxUndoSteps)
        {
            // Keep the most recent operations without letting the history grow without bound.
            var keep = _undoStack.Take(MaxUndoSteps).Reverse().ToList();
            _undoStack.Clear();
            foreach (var state in keep) _undoStack.Push(state);
        }
        if (_activeTab is not null && !_activeTab.IsDirty)
        {
            _activeTab.IsDirty = true;
            RebuildTabs();
        }
    }

    private void UndoLastAction()
    {
        if (_undoStack.Count == 0)
        {
            StatusText.Text = L("Nothing_To_Undo");
            return;
        }

        _selectedWireIds.Clear();
        ReleaseCapture();
        _project = _undoStack.Pop();
        _selected = null;
        _selectedComponentIds.Clear();
        _selectedWireId = null;
        _wireStart = null;
        _wireWaypoints.Clear();
        _wireMode = false;
        ClearLineChain();
        _drawingShapeStart = null;
        _selectingArea = false;
        _placingKind = null;
        _dragging = false;
        _dragUndoSaved = false;
        _dragOrigins.Clear();
        _wireDragOrigins.Clear();
        _hoverTerminal = null;
        ClearTerminalBatch();
        Redraw();
        StatusText.Text = L("Undo_Done");
    }

    private void ClearLineChain()
    {
        _lineChainFirstPoint = null;
        _lineChainActive = false;
        _activePolylineId = null;
    }

    private void CancelTool()
    {
        if (_resizingBoxId is Guid cancelBoxId)
        {
            var box = _project.Components.FirstOrDefault(c => c.Id == cancelBoxId);
            if (box is { Kind: ComponentKind.DrawEllipse })
            {
                if (_resizingBoxStartWidth > 0) box.CustomWidth = _resizingBoxStartWidth;
                if (_resizingBoxStartHeight > 0) box.CustomHeight = _resizingBoxStartHeight;
                if (_undoStack.Count > 0) _undoStack.Pop(); // снимок сделан при захвате ручки — больше не нужен
            }
            // Для прямоугольника снимок оставляем в стеке: Esc завершает жест, Ctrl+Z отменяет изменение.
            _resizingBoxId = null;
            _resizingCornerIndex = -1;
            ReleaseCapture();
            Redraw();
            return;
        }
        if (InlineTextEditor.IsVisible)
            CommitInlineTextEdit(true);
        _drawingShapeStart = null;
        ClearLineChain();
        _resizingBoxId = null;
        _resizingLineId = null;
        _resizingLineVertexIndex = -1;
        _resizingTextId = null;
        _resizingCornerIndex = -1;
        if (_handMode)
        {
            _handMode = false;
            UpdateHandToolAppearance();
            Cursor = new Cursor(StandardCursorType.Arrow);
        }
        ResetProbeMeasurement();
        _selectedWireIds.Clear();
        _hoveredInsertWireId = null;
        _reconnectingWireId = null;
        _isPlacingPaste = false;
        _placingKind = null; _wireMode = false; _wireStart = null;
        _wireWaypoints.Clear();
        _terminalBatchSource.Clear(); _terminalBatchTarget.Clear();
        _terminalBatchSourceComponent = null; _terminalBatchTargetComponent = null;
        _terminalPressPosition = null; _selected = null; _selectedComponentIds.Clear(); _selectedWireId = null;
        _movingWireId = null; _wireMoveOriginalPath = null; _wireMoveUndoSaved = false;
        _hoverTerminal = null;
        _selectingArea = false;
        ReleaseCapture();
        Redraw(); StatusText.Text = L("Tool_Cancelled");
    }

    private ComponentModel? HitComponent(Point point) => _project.Components.AsEnumerable().Reverse()
        .FirstOrDefault(c =>
        {
            if (c.Kind == ComponentKind.TextLabel)
            {
                var (textWidth, textHeight) = GetTextSize(c);
                return new Rect(c.X - 6, c.Y - 14, Math.Max(70, textWidth + 12), textHeight + 20).Contains(point);
            }

            if (c.Kind == ComponentKind.DrawLine)
            {
                var pts = GetPolylineWorldPoints(c);
                var tol = Math.Clamp(12.0 / _zoom, 7.0, 18.0);
                for (var i = 0; i < pts.Count - 1; i++)
                    if (DistanceToSegment(point, pts[i], pts[i + 1]) <= tol)
                        return true;
                return false;
            }

            if (c.Kind == ComponentKind.DrawRectangle)
            {
                var w = (c.CustomWidth > 0 ? c.CustomWidth : 80) / 2.0;
                var h = (c.CustomHeight > 0 ? c.CustomHeight : 50) / 2.0;
                var tol = Math.Clamp(10.0 / _zoom, 6.0, 16.0);
                var dx = Math.Abs(point.X - c.X);
                var dy = Math.Abs(point.Y - c.Y);

                if (dx > w + tol || dy > h + tol)
                    return false;

                if (w > tol && h > tol && dx < w - tol && dy < h - tol)
                    return false;

                return true;
            }

            if (c.Kind == ComponentKind.DrawEllipse)
            {
                var rx = (c.CustomWidth > 0 ? c.CustomWidth : 70) / 2.0;
                var ry = (c.CustomHeight > 0 ? c.CustomHeight : 50) / 2.0;
                var tol = Math.Clamp(10.0 / _zoom, 6.0, 16.0);
                var dx = point.X - c.X;
                var dy = point.Y - c.Y;

                var outerX = rx + tol;
                var outerY = ry + tol;
                if ((dx * dx) / (outerX * outerX) + (dy * dy) / (outerY * outerY) > 1.0)
                    return false;

                if (rx > tol && ry > tol)
                {
                    var innerX = rx - tol;
                    var innerY = ry - tol;
                    if ((dx * dx) / (innerX * innerX) + (dy * dy) / (innerY * innerY) < 1.0)
                        return false;
                }

                return true;
            }

            if (c.Kind == ComponentKind.WireJunction)
                return !_simulator.IsRunning && new Rect(c.X - 7, c.Y - 7, 14, 14).Contains(point);

            // Переводим точку клика в локальные координаты элемента с учётом поворота
            var angle = ((c.Rotation % 360) + 360) % 360 * Math.PI / 180.0;
            var rxLocal = (point.X - c.X) * Math.Cos(angle) + (point.Y - c.Y) * Math.Sin(angle);
            var ryLocal = -(point.X - c.X) * Math.Sin(angle) + (point.Y - c.Y) * Math.Cos(angle);

            // Маркеры питания (терминалы X1: L1/L2/L3, L/N, +/- и т.д.) — клеммы на lx = +40
            if (ComponentTerminals.IsPowerMarker(c.Kind))
            {
                var labelsCount = ComponentTerminals.GetPowerConductorLabels(c.Kind).Count;
                var halfH = Math.Max(12.0, (labelsCount - 1) * (ComponentTerminals.PoleSpacing / 2.0) + 10.0);
                return rxLocal >= -48 && rxLocal <= 33 && Math.Abs(ryLocal) <= halfH;
            }

            // Элементы с горизонтальными клеммами на lx = ±40
            if (c.Kind is ComponentKind.AcSupply or ComponentKind.Supply24V
                or ComponentKind.Motor or ComponentKind.DcMotor
                or ComponentKind.CircuitBreaker or ComponentKind.DifferentialBreaker
                or ComponentKind.CrossoverSwitch)
            {
                return Math.Abs(rxLocal) <= 28 && Math.Abs(ryLocal) <= 24;
            }

            // Многополюсные аппараты (клеммы на ly = ±30)
            var poles = c.Kind switch
            {
                ComponentKind.Breaker1PN or ComponentKind.Breaker2P or ComponentKind.Rcd1PN or ComponentKind.Contactor2P => 2,
                ComponentKind.Breaker3P or ComponentKind.Contactor3P or ComponentKind.ThermalRelay => 3,
                ComponentKind.Contactor4P or ComponentKind.Breaker3PN or ComponentKind.Rcd3PN or ComponentKind.SurgeProtector3PN => 4,
                _ => 1
            };

            if (poles > 1)
            {
                var halfSpan = (poles - 1) * (ComponentTerminals.PoleSpacing / 2.0);
                var leftExtra = c.Kind is ComponentKind.Rcd1PN or ComponentKind.Rcd3PN ? 38.0 : 28.0;
                return rxLocal >= -(halfSpan + leftExtra) && rxLocal <= halfSpan + 14.0 &&
                       Math.Abs(ryLocal) <= 24.0;
            }

            // Двухсекционные контакты (клеммы на lx = ±20, ly = ±30)
            if (c.Kind is ComponentKind.PushButtonNO_NC or ComponentKind.ToggleSwitchNO_NC
                or ComponentKind.AuxContactNO_NC or ComponentKind.ThermalRelayAuxNO_NC
                or ComponentKind.TimerOnOffContactNO_NC
                or ComponentKind.ConContact or ComponentKind.PushButtonCon or ComponentKind.ToggleSwitchCon)
            {
                return Math.Abs(rxLocal) <= 34.0 && Math.Abs(ryLocal) <= 24.0;
            }

            // Одиночные вертикальные элементы (клеммы на ly = ±30)
            var singleLeft = c.Kind is ComponentKind.PushButtonNO or ComponentKind.PushButtonNC
                or ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC
                or ComponentKind.LimitSwitchNO or ComponentKind.LimitSwitchNC
                or ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar
                or ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay
                or ComponentKind.OverloadNO or ComponentKind.ThermalRelayAuxNC
                ? 36.0
                : 22.0;
            var singleRight = c.Kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay
                or ComponentKind.Bell or ComponentKind.Siren
                ? 32.0
                : 22.0;

            return rxLocal >= -singleLeft && rxLocal <= singleRight && Math.Abs(ryLocal) <= 24.0;
        });

    private TerminalRef? FindNearestTerminal(Point point, double radius)
    {
        TerminalRef? best = null;
        var bestDistance = radius;
        foreach (var c in _project.Components)
        {
            foreach (var terminal in ComponentTerminals.Get(c))
            {
                var pos = TerminalPosition(c, terminal.Id);
                var distance = Len(pos - point);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = new TerminalRef(c.Id, terminal.Id);
                }
            }
        }
        return best;
    }

    private static (Point Start, Point End) GetDrawLineEndpoints(ComponentModel line)
    {
        var halfW = (line.CustomWidth > 0 ? line.CustomWidth : 80) / 2.0;
        var rad = (line.LineAngle ?? line.Rotation) * Math.PI / 180.0;
        var dx = halfW * Math.Cos(rad);
        var dy = halfW * Math.Sin(rad);
        return (new Point(line.X - dx, line.Y - dy), new Point(line.X + dx, line.Y + dy));
    }

    private static List<Point> GetPolylineWorldPoints(ComponentModel line)
    {
        if (line.LinePoints is { Count: >= 2 } pts)
            return pts.Select(p => new Point(line.X + p.X, line.Y + p.Y)).ToList();
        var (s, e) = GetDrawLineEndpoints(line);
        return new List<Point> { s, e };
    }

    private static void SetPolylineWorldPoints(ComponentModel line, IReadOnlyList<Point> worldPoints)
    {
        if (worldPoints.Count < 2) return;
        var minX = worldPoints.Min(p => p.X);
        var maxX = worldPoints.Max(p => p.X);
        var minY = worldPoints.Min(p => p.Y);
        var maxY = worldPoints.Max(p => p.Y);
        var cx = Snap((minX + maxX) / 2.0);
        var cy = Snap((minY + maxY) / 2.0);
        line.X = cx;
        line.Y = cy;
        line.LinePoints = worldPoints
            .Select(p => new WireWaypoint { X = p.X - cx, Y = p.Y - cy })
            .ToList();
    }

    private Point TerminalPosition(ComponentModel c, string terminalId)
    {
        var term = ComponentTerminals.Get(c).FirstOrDefault(t => t.Id == terminalId)
                   ?? ComponentTerminals.Get(c).FirstOrDefault();
        if (term is null) return new Point(c.X, c.Y);

        var angle = ((c.Rotation % 360) + 360) % 360 * Math.PI / 180.0;
        var x = term.OffsetX * Math.Cos(angle) - term.OffsetY * Math.Sin(angle);
        var y = term.OffsetX * Math.Sin(angle) + term.OffsetY * Math.Cos(angle);
        return new Point(c.X + x, c.Y + y);
    }

    private static bool UsesSequentialContactNumbers(ComponentModel c) =>
        c.Kind is ComponentKind.PushButtonNO or ComponentKind.PushButtonNC
            or ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC
            or ComponentKind.ConContact;

    private (string, string) GetContactTerminalNumbers(ComponentModel component)
    {
        var numbered = _project.Components.Where(UsesSequentialContactNumbers).ToList();
        var index = numbered.FindIndex(c => c.Id == component.Id);
        // A preview component is not in the project yet; show the numbers it will receive next.
        if (index < 0) index = numbered.Count;
        return ((index * 2 + 1).ToString(), (index * 2 + 2).ToString());
    }

    private string TerminalLabel(ComponentModel c, string terminalId)
    {
        if (UsesSequentialContactNumbers(c))
        {
            var numbers = GetContactTerminalNumbers(c);
            return terminalId == "L" ? numbers.Item1 : numbers.Item2;
        }
        return ComponentTerminals.Get(c).First(t => t.Id == terminalId).Label;
    }

    private void DeleteSelected()
    {
        if (_simulator.IsRunning) return;

        if (_selectedWireIds.Count > 0 || _selectedWireId is not null)
        {
            var toDelete = _selectedWireIds.ToList();
            if (_selectedWireId is Guid sw && !toDelete.Contains(sw))
                toDelete.Add(sw);

            if (toDelete.Count > 0)
            {
                PushUndoState();
                var count = _project.Wires.RemoveAll(w => toDelete.Contains(w.Id));
                PruneOrphanWireJunctions();
                _selectedWireIds.Clear();
                _selectedWireId = null;
                ClearTerminalBatch();
                Redraw();
                StatusText.Text = L("Wire_Deleted");
                return;
            }
        }

        if (_selectedComponentIds.Count == 0 && _selected is not null)
            _selectedComponentIds.Add(_selected.Id);
        if (_selectedComponentIds.Count == 0) return;

        var ids = _selectedComponentIds.ToHashSet();
        PushUndoState();
        _project.Components.RemoveAll(c => ids.Contains(c.Id));
        _project.Wires.RemoveAll(w => ids.Contains(w.StartComponentId) || ids.Contains(w.EndComponentId));
        PruneOrphanWireJunctions();
        _selected = null;
        _selectedComponentIds.Clear();
        ClearTerminalBatch();
        Redraw();
        StatusText.Text = L("Elements_Deleted", ids.Count);
    }

    private void PruneOrphanWireJunctions()
    {
        bool changed;
        do
        {
            changed = false;
            var junctions = _project.Components
                .Where(c => c.Kind == ComponentKind.WireJunction)
                .ToList();

            foreach (var junction in junctions)
            {
                var attached = _project.Wires
                    .Where(w => w.StartComponentId == junction.Id || w.EndComponentId == junction.Id)
                    .ToList();

                if (attached.Count <= 1)
                {
                    if (_project.Wires.RemoveAll(w =>
                            w.StartComponentId == junction.Id || w.EndComponentId == junction.Id) > 0)
                        changed = true;
                    if (_project.Components.Remove(junction))
                        changed = true;
                }
                else if (attached.Count == 2)
                {
                    var w1 = attached[0];
                    var w2 = attached[1];

                    var (otherStartId, otherStartTerm, w1Points) = w1.EndComponentId == junction.Id
                        ? (w1.StartComponentId, w1.StartTerminalId, (w1.Waypoints ?? new()).Select(p => new Point(p.X, p.Y)).ToList())
                        : (w1.EndComponentId, w1.EndTerminalId, (w1.Waypoints ?? new()).AsEnumerable().Reverse().Select(p => new Point(p.X, p.Y)).ToList());

                    var (otherEndId, otherEndTerm, w2Points) = w2.StartComponentId == junction.Id
                        ? (w2.EndComponentId, w2.EndTerminalId, (w2.Waypoints ?? new()).Select(p => new Point(p.X, p.Y)).ToList())
                        : (w2.StartComponentId, w2.StartTerminalId, (w2.Waypoints ?? new()).AsEnumerable().Reverse().Select(p => new Point(p.X, p.Y)).ToList());

                    var startComp = _project.Components.FirstOrDefault(c => c.Id == otherStartId);
                    var endComp = _project.Components.FirstOrDefault(c => c.Id == otherEndId);

                    _project.Wires.Remove(w1);
                    _project.Wires.Remove(w2);
                    _project.Components.Remove(junction);

                    if (startComp is not null && endComp is not null &&
                        !(otherStartId == otherEndId && otherStartTerm == otherEndTerm))
                    {
                        var pStart = TerminalPosition(startComp, otherStartTerm);
                        var pEnd = TerminalPosition(endComp, otherEndTerm);
                        var via = new List<Point>();
                        via.AddRange(w1Points);
                        via.Add(new Point(junction.X, junction.Y));
                        via.AddRange(w2Points);

                        var fullPath = BuildWirePath(pStart, pEnd, via);
                        var mergedWaypoints = fullPath.Skip(1).Take(Math.Max(0, fullPath.Count - 2))
                            .Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList();

                        _project.Wires.Add(new WireModel
                        {
                            StartComponentId = otherStartId,
                            StartTerminalId = otherStartTerm,
                            EndComponentId = otherEndId,
                            EndTerminalId = otherEndTerm,
                            ColorKey = w1.ColorKey,
                            Waypoints = mergedWaypoints
                        });
                    }
                    changed = true;
                }
            }
        }
        while (changed);

        // На случай замкнутого висящего контура из одних узлов без единого компонента
        var reachable = new HashSet<Guid>();
        var queue = new Queue<Guid>();
        foreach (var comp in _project.Components.Where(c => c.Kind != ComponentKind.WireJunction))
        {
            if (reachable.Add(comp.Id))
                queue.Enqueue(comp.Id);
        }
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var wire in _project.Wires)
            {
                if (wire.StartComponentId == id && reachable.Add(wire.EndComponentId))
                    queue.Enqueue(wire.EndComponentId);
                else if (wire.EndComponentId == id && reachable.Add(wire.StartComponentId))
                    queue.Enqueue(wire.StartComponentId);
            }
        }

        _project.Components.RemoveAll(c => c.Kind == ComponentKind.WireJunction && !reachable.Contains(c.Id));
        _project.Wires.RemoveAll(w =>
            _project.Components.All(c => c.Id != w.StartComponentId) ||
            _project.Components.All(c => c.Id != w.EndComponentId));
    }

    private List<Guid> GetThroughWireChain(Guid seedWireId)
    {
        var result = new List<Guid>();
        var visited = new HashSet<Guid>();
        var queue = new Queue<Guid>();

        if (!visited.Add(seedWireId)) return result;
        queue.Enqueue(seedWireId);

        Point DirectionIntoJunction(WireModel w, ComponentModel junction)
        {
            var sComp = _project.Components.FirstOrDefault(c => c.Id == w.StartComponentId);
            var eComp = _project.Components.FirstOrDefault(c => c.Id == w.EndComponentId);
            if (sComp is null || eComp is null) return default;
            var path = BuildWirePath(
                TerminalPosition(sComp, w.StartTerminalId),
                TerminalPosition(eComp, w.EndTerminalId),
                w.Waypoints?.Select(p => new Point(p.X, p.Y)));
            if (path.Count < 2) return default;
            var prev = w.EndComponentId == junction.Id ? path[^2] : path[1];
            var v = new Point(prev.X - junction.X, prev.Y - junction.Y);
            var len = Len(v);
            return len > 0.01 ? new Point(v.X / len, v.Y / len) : default;
        }

        while (queue.Count > 0)
        {
            var wid = queue.Dequeue();
            result.Add(wid);
            var wire = _project.Wires.FirstOrDefault(w => w.Id == wid);
            if (wire is null) continue;

            foreach (var endCompId in new[] { wire.StartComponentId, wire.EndComponentId })
            {
                var junction = _project.Components.FirstOrDefault(c => c.Id == endCompId && c.Kind == ComponentKind.WireJunction);
                if (junction is null) continue;

                var inDir = DirectionIntoJunction(wire, junction);
                var continuation = _project.Wires
                    .Where(other => other.Id != wire.Id &&
                                    (other.StartComponentId == junction.Id || other.EndComponentId == junction.Id))
                    .Select(other =>
                    {
                        var outDir = DirectionIntoJunction(other, junction);
                        var dot = inDir.X * outDir.X + inDir.Y * outDir.Y; // -1 = прямое продолжение 180°
                        return (Wire: other, Dot: dot, SameColor: other.ColorKey == wire.ColorKey);
                    })
                    .Where(x => x.Dot <= -0.95)
                    .OrderBy(x => x.Dot)
                    .ThenByDescending(x => x.SameColor)
                    .FirstOrDefault();

                if (continuation.Wire is not null && visited.Add(continuation.Wire.Id))
                    queue.Enqueue(continuation.Wire.Id);
            }
        }

        return result;
    }

    // private void RotateSelected_Click(object sender, RoutedEventArgs e) => RotateSelected();
    private void RotateSelected()
    {
        if (_simulator.IsRunning) { StatusText.Text = L("Sim_Stop_Before_Rotate"); return; }
        if (_placingKind is not null && _selected is null)
        {
            _placingRotation = (_placingRotation + 90) % 360;
            Redraw();
            StatusText.Text = L("Rotate_Preview", _placingRotation);
            return;
        }
        if (_selectedComponentIds.Count == 0 && _selected is not null)
            _selectedComponentIds.Add(_selected.Id);
        if (_selectedComponentIds.Count == 0) { StatusText.Text = L("Rotate_Select_First"); return; }

        PushUndoState();
        foreach (var component in _project.Components.Where(c => _selectedComponentIds.Contains(c.Id)))
        {
            if (component.Kind == ComponentKind.DrawLine)
            {
                if (component.LinePoints is { Count: >= 2 } pts)
                {
                    foreach (var p in pts)
                    {
                        var oldX = p.X;
                        p.X = -p.Y;
                        p.Y = oldX;
                    }
                }
                else if (component.LineAngle is double la)
                {
                    component.LineAngle = la + 90;
                    component.Rotation = (int)Math.Round((la + 90) % 360);
                }
                else
                {
                    component.Rotation = (component.Rotation + 90) % 360;
                }
            }
            else
            {
                component.Rotation = (component.Rotation + 90) % 360;
            }
        }
        RerouteWiresForComponents(_selectedComponentIds);
        Redraw();
        StatusText.Text = L("Rotated_Count", _selectedComponentIds.Count);
    }

    private void RemoveControls(IEnumerable<Control> controls)
    {
        foreach (var control in controls) SchematicCanvas.Children.Remove(control);
    }

    private int ComputeComponentStateHash(ComponentModel c, string colorHex)
    {
        var selected = _selectedComponentIds.Contains(c.Id);
        var isDimmed = !_simulator.IsEnergized(c.Id) && c.Kind != ComponentKind.WireJunction;
        var contactClosed = c.Kind is ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P
            ? _simulator.IsContactorClosed(c.Id, _project)
            : c.Kind == ComponentKind.ThermalRelay
                ? true
                : _simulator.GetContactClosed(c.Id, c.Kind);

        var poleMask = 0;
        if (c.Kind is ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P)
        {
            var count = c.Kind == ComponentKind.Contactor2P ? 2 : c.Kind == ComponentKind.Contactor3P ? 3 : 4;
            for (var p = 0; p < count; p++)
                if (_simulator.IsContactorPoleConducting(c.Id, p)) poleMask |= 1 << p;
        }

        var bellOn = c.Kind == ComponentKind.Bell && _simulator.IsEnergized(c.Id);
        var sirenOn = c.Kind == ComponentKind.Siren && _simulator.IsEnergized(c.Id);
        var h1 = HashCode.Combine(colorHex, selected, isDimmed, contactClosed, poleMask, c.Tag, c.Rotation, c.X);
        var h2 = HashCode.Combine(c.Y, _simulator.IsEnergized(c.Id), _simulator.IsTimerOutputActive(c.Id),
            _simulator.GetMotorConnectionMode(c.Id), _simulator.IsMotorClockwise(c.Id),
            _simulator.IsFuseBlown(c.Id), bellOn, sirenOn);
        var h3 = HashCode.Combine(_blinkOn, c.Kind);
        return HashCode.Combine(h1, h2, h3);
    }

private void Redraw()
    {
        try
        {
            _overlayDrawing = false;
            OverlayCanvas?.Children.Clear();
            _shortCircuitBlinkVisuals.Clear();
            _importWarningVisuals.Clear();
            _importWarningRings.Clear();
            _currentFlowDots.Clear();
            _blinkingLampVisuals.Clear();
            _timerBadgeVisuals.Clear();

            var simRunning = _simulator.IsRunning;
            var simCacheFresh = simRunning && _simComponentCache.Count == 0 && _simWireCache.Count == 0;
            if (!simRunning)
            {
                _simComponentCache.Clear();
                _simWireCache.Clear();
            }

            // The grid never changes, so it is built once and kept as the first children of the canvas.
            // When it is rebuilt (e.g. on a theme switch) the whole canvas is cleared, so the
            // simulation caches must be invalidated as well — otherwise wires whose colour did
            // not change would be skipped and mask-arc backings would keep the old background.
            if (_gridCount < 0)
            {
                _simComponentCache.Clear();
                _simWireCache.Clear();
                SchematicCanvas.Children.Clear();
                DrawGrid();
                _gridCount = SchematicCanvas.Children.Count;
            }
            else if ((!simRunning || simCacheFresh) && SchematicCanvas.Children.Count > _gridCount)
            {
                SchematicCanvas.Children.RemoveRange(_gridCount, SchematicCanvas.Children.Count - _gridCount);
            }

            var simDynamic = new List<Control>();
            var inlinePreview = GetActiveInlinePreview();
            var verticalWireSegments = new List<(Point A, Point B)>();
            var wirePaths = new Dictionary<Guid, IReadOnlyList<Point>>(_project.Wires.Count);
            foreach (var w in _project.Wires)
            {
                if (w.Id == _reconnectingWireId) continue;
                var ws = _project.Components.FirstOrDefault(c => c.Id == w.StartComponentId);
                var we = _project.Components.FirstOrDefault(c => c.Id == w.EndComponentId);
                if (ws is null || we is null) continue;
                var wp = BuildWirePath(
                    TerminalPosition(ws, w.StartTerminalId),
                    TerminalPosition(we, w.EndTerminalId),
                    w.Waypoints?.Select(p => new Point(p.X, p.Y)));
                wirePaths[w.Id] = wp;
                for (var i = 0; i < wp.Count - 1; i++)
                {
                    if (Math.Abs(wp[i].X - wp[i + 1].X) < 0.5)
                        verticalWireSegments.Add((wp[i], wp[i + 1]));
                }
            }

            foreach (var wire in _project.Wires)
            {
                if (wire.Id == _reconnectingWireId) continue;

                if (!wirePaths.TryGetValue(wire.Id, out var path)) continue;

                if (inlinePreview is { } ip && ip.Wire.Id == wire.Id)
                {
                    var terms = ComponentTerminals.Get(ip.Ghost);
                    if (terms.Count == 2)
                    {
                        var termA = terms[0];
                        var termB = terms[1];
                        var posA = TerminalPosition(ip.Ghost, termA.Id);
                        var posB = TerminalPosition(ip.Ghost, termB.Id);
                        var p1 = ip.Path[ip.SegmentIndex];
                        var p2 = ip.Path[ip.SegmentIndex + 1];
                        if ((p2.X - p1.X) * (posB.X - posA.X) + (p2.Y - p1.Y) * (posB.Y - posA.Y) < 0)
                        {
                            (termA, termB) = (termB, termA);
                            (posA, posB) = (posB, posA);
                        }

                        var leftPath = BuildWirePath(ip.Path[0], posA, ip.Path.Skip(1).Take(ip.SegmentIndex));
                        var rightPath = BuildWirePath(posB, ip.Path[^1], ip.Path.Skip(ip.SegmentIndex + 1).Take(Math.Max(0, ip.Path.Count - ip.SegmentIndex - 2)));
                        DrawWirePath(leftPath, "#38BDF8", highlighted: true);
                        DrawWirePath(rightPath, "#38BDF8", highlighted: true);
                        continue;
                    }
                }

                var wireColor = WireColorHex(wire.ColorKey);
                var selected = _selectedWireIds.Contains(wire.Id);
                CachedWireVisual? cachedWire = null;
                if (simRunning && _simWireCache.TryGetValue(wire.Id, out var existingWire))
                {
                    cachedWire = existingWire;
                    if (cachedWire.ColorHex != wireColor)
                    {
                        foreach (var shape in cachedWire.ColoredShapes) shape.Stroke = Brush(wireColor);
                        cachedWire = cachedWire with { ColorHex = wireColor };
                        _simWireCache[wire.Id] = cachedWire;
                    }
                    if (cachedWire.Selected != selected)
                    {
                        RemoveControls(cachedWire.AllControls);
                        _simWireCache.Remove(wire.Id);
                        cachedWire = null;
                    }
                }

                if (cachedWire is null)
                {
                    var startIdx = SchematicCanvas.Children.Count;
                    DrawWirePath(path, wireColor, selected: selected, verticalSegments: verticalWireSegments);
                    if (simRunning)
                    {
                        var added = SchematicCanvas.Children.Cast<Control>().Skip(startIdx).ToList();
                        var colored = added
                            .Where(s => s is Line || (s is Avalonia.Controls.Shapes.Path p && p.ZIndex == 10))
                            .Cast<Shape>().ToList();
                        _simWireCache[wire.Id] = new CachedWireVisual(colored, added, wireColor, selected);
                    }
                }

                if (simRunning)
                {
                    if (_simulator.ShortCircuitWireIds.Contains(wire.Id))
                    {
                        for (var i = 0; i < path.Count - 1; i++)
                        {
                            var highlight = new Line
                            {
                                StartPoint = path[i],
                                EndPoint = path[i + 1],
                                Stroke = Brush("#EF4444"),
                                StrokeThickness = 6.0,
                                Opacity = _blinkOn ? 0.95 : 0.18,
                                IsHitTestVisible = false
                            };
                            simDynamic.Add(highlight);
                            _shortCircuitBlinkVisuals.Add(highlight);
                        }
                    }
                    if (IsCurrentFlowWire(wire))
                        DrawCurrentFlowDots(path, wire.Id, _simulator.IsWireDcCurrent(wire.Id), simDynamic);
                }
            }

            foreach (var c in _project.Components)
            {
                var color = !simRunning && _selectedComponentIds.Contains(c.Id)
                    ? "#2563EB"
                    : GetComponentColor(c);
                var stateHash = simRunning ? ComputeComponentStateHash(c, color) : 0;
                SimComponentVisual? cachedComponent = null;
                if (simRunning && _simComponentCache.TryGetValue(c.Id, out cachedComponent) &&
                    cachedComponent.StateHash == stateHash &&
                    c.Kind is not (ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay))
                {
                    // Ничего не перерисовываем: визуал компонента ещё актуален.
                }
                else
                {
                    if (simRunning && cachedComponent is not null)
                        RemoveControls(cachedComponent.AllControls);

                    var startIdx = SchematicCanvas.Children.Count;
                    DrawComponent(c, Brush(color));
                    if (simRunning)
                    {
                        var added = SchematicCanvas.Children.Cast<Control>().Skip(startIdx).ToList();
                        var visual = added.FirstOrDefault() as Canvas ?? SchematicCanvas;
                        _simComponentCache[c.Id] = new SimComponentVisual(visual, stateHash, added);
                    }
                }

                if (simRunning && _simulator.ShortCircuitComponentIds.Contains(c.Id))
                {
                    var faultRect = new Rectangle
                    {
                        Width = 76,
                        Height = 68,
                        RadiusX = 6,
                        RadiusY = 6,
                        Stroke = Brush("#EF4444"),
                        StrokeThickness = 2.5,
                        Fill = Brush("#28EF4444"),
                        Opacity = _blinkOn ? 0.95 : 0.18,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(faultRect, c.X - 38);
                    Canvas.SetTop(faultRect, c.Y - 34);
                    simDynamic.Add(faultRect);
                    _shortCircuitBlinkVisuals.Add(faultRect);
                }
            }
            if (_isPlacingPaste && !_simulator.IsRunning && _clipboardComponents.Count > 0)
            {
                var targetCenter = new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
                var deltaX = targetCenter.X - _clipboardCenter.X;
                var deltaY = targetCenter.Y - _clipboardCenter.Y;

                // Рисуем провода из буфера
                foreach (var w in _clipboardWires)
                {
                    
                    var startComp = _clipboardComponents.FirstOrDefault(c => c.Id == w.StartComponentId);
                    var endComp = _clipboardComponents.FirstOrDefault(c => c.Id == w.EndComponentId);
                    if (startComp is null || endComp is null) continue;

                    var tempStart = new ComponentModel { X = Snap(startComp.X + deltaX), Y = Snap(startComp.Y + deltaY), Rotation = startComp.Rotation, Kind = startComp.Kind };
                    var tempEnd = new ComponentModel { X = Snap(endComp.X + deltaX), Y = Snap(endComp.Y + deltaY), Rotation = endComp.Rotation, Kind = endComp.Kind };

                    var pStart = TerminalPosition(tempStart, w.StartTerminalId);
                    var pEnd = TerminalPosition(tempEnd, w.EndTerminalId);
                    var waypoints = (w.Waypoints ?? new List<WireWaypoint>()).Select(p => new Point(Snap(p.X + deltaX), Snap(p.Y + deltaY)));
                    var path = BuildWirePath(pStart, pEnd, waypoints);
                    DrawWirePath(path, WireColorHex(w.ColorKey), dashed: true);
                }

                foreach (var c in _clipboardComponents)
                {
                    
                    var preview = new ComponentModel
                    {
                        Kind = c.Kind,
                        Tag = c.Tag,
                        X = Snap(c.X + deltaX),
                        Y = Snap(c.Y + deltaY),
                        CustomWidth = c.CustomWidth,
                        CustomHeight = c.CustomHeight,
                        FontSize = c.FontSize,
                        Rotation = c.Rotation,
                        LineAngle = c.LineAngle,
                        LinePoints = c.LinePoints?.Select(p => new WireWaypoint { X = p.X, Y = p.Y }).ToList(),
                        Phases = c.Phases,
                        Voltage = c.Voltage
                    };
                    DrawComponent(preview, Brush("#7896C4"), true);
                }
            }

            if (simRunning)
                foreach (var shortPoint in _simulator.ShortCircuitPoints)
                    DrawShortCircuitSpark(new Point(shortPoint.X, shortPoint.Y), simDynamic);

            _simDynamicVisuals.Clear();
            _simDynamicVisuals.AddRange(simDynamic);

            DrawCrossReferences();
            UpdatePropertiesBar();
            DrawOverlay();

            ApplyZoomToSchematicText(SchematicCanvas);
            if (OverlayCanvas is not null)
                ApplyZoomToSchematicText(OverlayCanvas);
        }
        catch (Exception ex)
        {
            StatusText.Text = L("Draw_Error", ex.Message);
        }
    }

    private static string NormalizeTag(string? tag) =>
        string.IsNullOrWhiteSpace(tag) ? "" : tag.Trim().TrimStart('-');

    private enum LinkGroup { None, CoilRelay, Timer, Thermal, SwitchGroup }

    private static LinkGroup GetLinkGroup(ComponentKind k) => k switch
    {
        ComponentKind.Coil or ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P
            or ComponentKind.AuxContactNO or ComponentKind.AuxContactNC or ComponentKind.AuxContactNO_NC or ComponentKind.ConContact
            or ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN or ComponentKind.Breaker2P
            or ComponentKind.Breaker3P or ComponentKind.Breaker3PN or ComponentKind.Rcd1PN or ComponentKind.Rcd3PN
            or ComponentKind.CircuitBreaker or ComponentKind.DifferentialBreaker => LinkGroup.CoilRelay,

        ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay
            or ComponentKind.TimerOnContactNO or ComponentKind.TimerOnContactNC
            or ComponentKind.TimerOffContactNO or ComponentKind.TimerOffContactNC
            or ComponentKind.TimerOnOffContactNO_NC => LinkGroup.Timer,

        ComponentKind.ThermalRelay or ComponentKind.OverloadNC or ComponentKind.OverloadNO
            or ComponentKind.ThermalRelayAuxNC or ComponentKind.ThermalRelayAuxNO_NC => LinkGroup.Thermal,

        ComponentKind.PushButtonNO or ComponentKind.PushButtonNC or ComponentKind.PushButtonNO_NC or ComponentKind.PushButtonCon
            or ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC or ComponentKind.ToggleSwitchNO_NC or ComponentKind.ToggleSwitchCon
            or ComponentKind.LimitSwitchNO or ComponentKind.LimitSwitchNC or ComponentKind.CrossoverSwitch => LinkGroup.SwitchGroup,

        _ => LinkGroup.None
    };

    private static bool IsControlMaster(ComponentKind k) =>
        k is ComponentKind.Coil
            or ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay
            or ComponentKind.ThermalRelay or ComponentKind.OverloadNC
            or ComponentKind.PushButtonNO or ComponentKind.PushButtonNC or ComponentKind.PushButtonNO_NC or ComponentKind.PushButtonCon
            or ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN or ComponentKind.Breaker2P
            or ComponentKind.Breaker3P or ComponentKind.Breaker3PN or ComponentKind.Rcd1PN or ComponentKind.Rcd3PN
            or ComponentKind.CircuitBreaker or ComponentKind.DifferentialBreaker;

    private static bool IsControlledSlave(ComponentKind k) =>
        k is ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P
            or ComponentKind.AuxContactNO or ComponentKind.AuxContactNC or ComponentKind.AuxContactNO_NC or ComponentKind.ConContact
            or ComponentKind.TimerOnContactNO or ComponentKind.TimerOnContactNC
            or ComponentKind.TimerOffContactNO or ComponentKind.TimerOffContactNC or ComponentKind.TimerOnOffContactNO_NC
            or ComponentKind.OverloadNO or ComponentKind.ThermalRelayAuxNC or ComponentKind.ThermalRelayAuxNO_NC;

    // Highlights all parts that share the tag of the selected control element and marks
    // orphaned contacts (tag without a matching master) with a small "?" badge.
    private void DrawCrossReferences()
    {
        // Для каждого типа управляемых контактов собираем допустимые теги мастеров
        var coilMasters = _project.Components
            .Where(c => c.Kind is ComponentKind.Coil or ComponentKind.PushButtonNO or ComponentKind.PushButtonNC
                or ComponentKind.PushButtonNO_NC or ComponentKind.PushButtonCon
                or ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN or ComponentKind.Breaker2P
                or ComponentKind.Breaker3P or ComponentKind.Breaker3PN or ComponentKind.Rcd1PN or ComponentKind.Rcd3PN
                or ComponentKind.CircuitBreaker or ComponentKind.DifferentialBreaker)
            .Select(c => NormalizeTag(c.Tag)).Where(t => t != "").ToHashSet(StringComparer.OrdinalIgnoreCase);

        var timerMasters = _project.Components
            .Where(c => c.Kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay)
            .Select(c => NormalizeTag(c.Tag)).Where(t => t != "").ToHashSet(StringComparer.OrdinalIgnoreCase);

        var thermalMasters = _project.Components
            .Where(c => c.Kind is ComponentKind.ThermalRelay or ComponentKind.OverloadNC)
            .Select(c => NormalizeTag(c.Tag)).Where(t => t != "").ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 1. Предупреждающий "?" на контактах/контакторах без мастера
        if (!_simulator.IsRunning)
        {
            foreach (var c in _project.Components.Where(c => IsControlledSlave(c.Kind)))
            {
                var normTag = NormalizeTag(c.Tag);
                var hasMaster = normTag != "" && GetLinkGroup(c.Kind) switch
                {
                    LinkGroup.Timer => timerMasters.Contains(normTag),
                    LinkGroup.Thermal => thermalMasters.Contains(normTag),
                    _ => coilMasters.Contains(normTag) || thermalMasters.Contains(normTag)
                };
                if (hasMaster) continue;

                var badge = new Border
                {
                    Width = 13, Height = 13, CornerRadius = new CornerRadius(6.5),
                    Background = Brush("#F59E0B"), BorderBrush = Brush("#78350F"), BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = "?", Foreground = Brushes.White, FontSize = 9, FontWeight = FontWeight.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Tag = "NoZoom"
                    }
                };
                ToolTip.SetTip(badge, L("CrossRef_NoMaster_Tooltip", c.Tag));
                var badgeX = c.Kind switch
                {
                    ComponentKind.Contactor3P => c.X + 28,
                    ComponentKind.Contactor4P => c.X + 38,
                    ComponentKind.Contactor2P or ComponentKind.ThermalRelayAuxNO_NC
                        or ComponentKind.AuxContactNO_NC or ComponentKind.TimerOnOffContactNO_NC => c.X + 24,
                    _ => c.X + 16
                };
                Canvas.SetLeft(badge, badgeX);
                Canvas.SetTop(badge, c.Y - 26);
                SchematicCanvas.Children.Add(badge);
            }
        }

        // 2. Подсветка всех связанных элементов при выделении одного из них
        if (_selected is null) return;
        var selectedTag = NormalizeTag(_selected.Tag);
        var selectedGroup = GetLinkGroup(_selected.Kind);
        if (selectedTag == "" || selectedGroup == LinkGroup.None) return;

        foreach (var other in _project.Components)
        {
            if (other.Id == _selected.Id) continue;
            var otherGroup = GetLinkGroup(other.Kind);
            if (otherGroup == LinkGroup.None) continue;

            // Связываем элементы своей группы (плюс термореле может управлять AuxContactNO/NC в общих цепях)
            var compatible = otherGroup == selectedGroup ||
                             (selectedGroup == LinkGroup.Thermal && otherGroup == LinkGroup.CoilRelay && IsControlledSlave(other.Kind)) ||
                             (otherGroup == LinkGroup.Thermal && selectedGroup == LinkGroup.CoilRelay && IsControlMaster(other.Kind));
            if (!compatible) continue;
            if (!string.Equals(NormalizeTag(other.Tag), selectedTag, StringComparison.OrdinalIgnoreCase)) continue;

            var boxW = other.Kind switch
            {
                ComponentKind.Breaker3PN or ComponentKind.Rcd3PN or ComponentKind.Contactor4P => 106.0,
                ComponentKind.Breaker3P or ComponentKind.Contactor3P or ComponentKind.ThermalRelay => 88.0,
                ComponentKind.Breaker1PN or ComponentKind.Breaker2P or ComponentKind.Rcd1PN or ComponentKind.Contactor2P
                    or ComponentKind.ThermalRelayAuxNO_NC or ComponentKind.AuxContactNO_NC
                    or ComponentKind.PushButtonNO_NC or ComponentKind.ToggleSwitchNO_NC
                    or ComponentKind.TimerOnOffContactNO_NC => 84.0,
                _ => 68.0
            };

            var linkBox = new Rectangle
            {
                Width = boxW, Height = 64, RadiusX = 6, RadiusY = 6,
                Stroke = Brush("#38BDF8"), StrokeThickness = 1.6,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Fill = Brush("#1838BDF8"),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(linkBox, other.X - boxW / 2.0);
            Canvas.SetTop(linkBox, other.Y - 32);
            SchematicCanvas.Children.Add(linkBox);
        }
    }

    // Compact properties strip shown at the bottom of the viewport for a single selection.
    private void UpdatePropertiesBar()
    {
        if (SelectedPropsBar is null) return;

        var show = !_simulator.IsRunning &&
                   _selected is not null &&
                   _selectedComponentIds.Count == 1 &&
                   _selected.Kind != ComponentKind.WireJunction;

        SelectedPropsBar.IsVisible = show;
        if (!show || _selected is null)
        {
            _propBarComponentId = null;
            return;
        }

        _propBarComponentId = _selected.Id;
        PropKindText.Text = FriendlyName(_selected.Kind);
        if (!PropTagBox.IsFocused)
            PropTagBox.Text = _selected.Tag;

        var isTimer = _selected.Kind is ComponentKind.TimerOnDelay
            or ComponentKind.TimerOffDelay
            or ComponentKind.TimerOnOffDelay;
        PropTimerPanel.IsVisible = isTimer;
        if (isTimer)
        {
            if (!PropTonBox.IsFocused)
                PropTonBox.Text = _selected.DelayOnSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            if (!PropTofBox.IsFocused)
                PropTofBox.Text = _selected.DelayOffSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            PropTonBox.IsEnabled = _selected.Kind != ComponentKind.TimerOffDelay;
            PropTofBox.IsEnabled = _selected.Kind != ComponentKind.TimerOnDelay;
        }

        PropLampColorPanel.IsVisible = _selected.Kind is ComponentKind.Lamp or ComponentKind.BlinkingLamp;
    }

    private void ApplyPropTag()
    {
        if (_selected is null || _selected.Id != _propBarComponentId) return;
        var next = PropTagBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(next) || next == _selected.Tag) return;

        PushUndoState();
        _selected.Tag = next;
        Redraw();
    }

    private void PropTagBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyPropTag();
        TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        e.Handled = true;
    }

    private void PropTagBox_LostFocus(object? sender, RoutedEventArgs e) => ApplyPropTag();

    private void ApplyPropTimers()
    {
        if (_selected is null || _selected.Id != _propBarComponentId) return;
        var changed = false;

        if (double.TryParse(PropTonBox.Text?.Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var ton))
        {
            ton = Math.Clamp(ton, 0, 3600);
            if (Math.Abs(ton - _selected.DelayOnSeconds) > 0.001)
            {
                PushUndoState();
                _selected.DelayOnSeconds = ton;
                changed = true;
            }
        }

        if (double.TryParse(PropTofBox.Text?.Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var tof))
        {
            tof = Math.Clamp(tof, 0, 3600);
            if (Math.Abs(tof - _selected.DelayOffSeconds) > 0.001)
            {
                if (!changed) PushUndoState();
                _selected.DelayOffSeconds = tof;
                changed = true;
            }
        }

        if (changed) Redraw();
    }

    private void PropTimer_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyPropTimers();
        TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        e.Handled = true;
    }

    private void PropTimer_LostFocus(object? sender, RoutedEventArgs e) => ApplyPropTimers();

    private void PropLampColor_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null || sender is not Button { Tag: string hex }) return;
        if (_selected.GlowColorHex == hex) return;

        PushUndoState();
        _selected.GlowColorHex = hex;
        Redraw();
    }

    // Lightweight redraw used while hovering / dragging previews: only the overlay is
    // rebuilt, the static schematic (components, wires) stays untouched.
    private void RedrawOverlay()
    {
        DrawOverlay();
        if (OverlayCanvas is not null)
            ApplyZoomToSchematicText(OverlayCanvas);
    }

    private void DrawOverlay()
    {
        var overlay = OverlayCanvas ?? SchematicCanvas;
        if (OverlayCanvas is not null)
            OverlayCanvas.Children.Clear();
        _overlayDrawing = OverlayCanvas is not null;
        try
        {
            if (_drawingShapeStart is Point sp && _placingKind is ComponentKind sk && !_simulator.IsRunning)
            {
                var ep = new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
                if (sk == ComponentKind.DrawLine) DrawTerminal(sp.X, sp.Y, true, OverlayCanvas);
                if (_lineChainActive && _lineChainFirstPoint is Point chainStart && Len(chainStart - sp) > 1)
                {
                    var ring = new Ellipse { Width = 15, Height = 15, Stroke = Brush("#D97706"), StrokeThickness = 1.4, IsHitTestVisible = false };
                    Canvas.SetLeft(ring, chainStart.X - 7.5); Canvas.SetTop(ring, chainStart.Y - 7.5);
                    overlay.Children.Add(ring);
                }
                if (sk == ComponentKind.DrawLine)
                {
                    var dist = Len(ep - sp);
                    if (dist >= 2)
                    {
                        var exactAngle = Math.Atan2(ep.Y - sp.Y, ep.X - sp.X) * 180.0 / Math.PI;
                        DrawComponent(new ComponentModel { Kind = ComponentKind.DrawLine, X = (sp.X + ep.X) / 2.0, Y = (sp.Y + ep.Y) / 2.0, CustomWidth = dist, LineAngle = exactAngle, Rotation = (int)Math.Round(exactAngle) }, Brush("#7896C4"), true, OverlayCanvas);
                    }
                }
                else
                {
                    DrawComponent(new ComponentModel { Kind = sk, X = (sp.X + ep.X) / 2.0, Y = (sp.Y + ep.Y) / 2.0, CustomWidth = Math.Max(10, Math.Abs(ep.X - sp.X)), CustomHeight = Math.Max(10, Math.Abs(ep.Y - sp.Y)) }, Brush("#7896C4"), true, OverlayCanvas);
                }
            }
            else
            {
                var previewKind = _placingKind ?? (_dragOverCanvas ? _dragInFlight?.Kind : null);
                if (previewKind is not null && !_simulator.IsRunning)
                {
                    if (previewKind is ComponentKind.DrawLine or ComponentKind.DrawRectangle or ComponentKind.DrawEllipse)
                    {
                        var p0 = new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
                        DrawTerminal(p0.X, p0.Y, true, OverlayCanvas);
                    }
                    else
                    {
                        var baseRot = _placingKind is not null ? _placingRotation : (ComponentTerminals.IsPowerMarker(previewKind.Value) ? 90 : 0);
                        var snapHit = _hoveredInsertWireId is not null ? FindWireForInlineInsert(previewKind.Value, _cursorPosition, baseRot) : null;
                        DrawComponent(new ComponentModel
                        {
                            Kind = previewKind.Value, Tag = "?",
                            X = snapHit?.SnapX ?? Snap(_cursorPosition.X), Y = snapHit?.SnapY ?? Snap(_cursorPosition.Y),
                            Rotation = snapHit?.Rotation ?? baseRot,
                            Phases = previewKind == ComponentKind.AcSupply ? _pendingAcPhases : 1,
                            Voltage = previewKind == ComponentKind.AcSupply ? _pendingAcVoltage : 230
                        }, Brush("#7896C4"), true, OverlayCanvas);
                    }
                }
            }

            if (_wireStart is not null && _wireMode)
            {
                var startComponent = _project.Components.FirstOrDefault(c => c.Id == _wireStart.Value.ComponentId);
                if (startComponent is not null)
                {
                    var a = TerminalPosition(startComponent, _wireStart.Value.TerminalId);
                    var hoverComp = _hoverTerminal is not null ? _project.Components.FirstOrDefault(c => c.Id == _hoverTerminal.Value.ComponentId) : null;
                    var target = hoverComp is not null
                        ? TerminalPosition(hoverComp, _hoverTerminal!.Value.TerminalId)
                        : (HitWire(_cursorPosition) is Guid hoverWireId &&
                           TryGetSnapPointOnWire(hoverWireId, _cursorPosition, out var wireSnapPt)
                            ? wireSnapPt
                            : new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y)));
                    var path = BuildWirePath(a, target, _wireWaypoints, _wirePreviewHorizFirst);
                    DrawWirePath(path, WireColorHex(_selectedWireColorKey), dashed: true, target: OverlayCanvas);
                    DrawTerminal(a.X, a.Y, true, OverlayCanvas);
                    if (hoverComp is null && HitWire(_cursorPosition) is not null)
                        DrawTerminal(target.X, target.Y, true, OverlayCanvas);
                }
            }
            if (_reconnectingWireId is Guid recId && !_simulator.IsRunning)
            {
                var recWire = _project.Wires.FirstOrDefault(w => w.Id == recId);
                if (recWire is not null)
                {
                    var fixedCompId = _reconnectingStartEnd ? recWire.EndComponentId : recWire.StartComponentId;
                    var fixedTermId = _reconnectingStartEnd ? recWire.EndTerminalId : recWire.StartTerminalId;
                    var fixedComp = _project.Components.FirstOrDefault(c => c.Id == fixedCompId);
                    if (fixedComp is not null)
                    {
                        var fixedPt = TerminalPosition(fixedComp, fixedTermId);
                        var hoverComp = _hoverTerminal is not null ? _project.Components.FirstOrDefault(c => c.Id == _hoverTerminal.Value.ComponentId) : null;
                        var targetPt = hoverComp is not null ? TerminalPosition(hoverComp, _hoverTerminal!.Value.TerminalId) : new Point(Snap(_cursorPosition.X), Snap(_cursorPosition.Y));
                        DrawWirePath(BuildWirePath(fixedPt, targetPt, null), WireColorHex(recWire.ColorKey), dashed: true, target: OverlayCanvas);
                        DrawTerminal(fixedPt.X, fixedPt.Y, true, OverlayCanvas);
                    }
                }
            }

            foreach (var terminal in _terminalBatchSource)
            {
                var comp = _project.Components.FirstOrDefault(c => c.Id == terminal.ComponentId);
                if (comp is not null) DrawBatchTerminal(TerminalPosition(comp, terminal.TerminalId), isTarget: false, OverlayCanvas);
            }
            foreach (var terminal in _terminalBatchTarget)
            {
                var comp = _project.Components.FirstOrDefault(c => c.Id == terminal.ComponentId);
                if (comp is not null) DrawBatchTerminal(TerminalPosition(comp, terminal.TerminalId), isTarget: true, OverlayCanvas);
            }
            if (_hoverTerminal is not null)
            {
                var hoverComp = _project.Components.FirstOrDefault(c => c.Id == _hoverTerminal.Value.ComponentId);
                if (hoverComp is not null) DrawTerminal(TerminalPosition(hoverComp, _hoverTerminal.Value.TerminalId).X, TerminalPosition(hoverComp, _hoverTerminal.Value.TerminalId).Y, true);
            }

            if (_selectingArea)
            {
                var rect = new Rect(new Point(Math.Min(_selectionStart.X, _selectionCurrent.X), Math.Min(_selectionStart.Y, _selectionCurrent.Y)),
                    new Point(Math.Max(_selectionStart.X, _selectionCurrent.X), Math.Max(_selectionStart.Y, _selectionCurrent.Y)));
                var selectionShape = new Rectangle { Width = rect.Width, Height = rect.Height, Stroke = Brush("#2563EB"), StrokeThickness = 1.2, StrokeDashArray = new DoubleCollection { 3, 2 }, Fill = Brush("#DBEAFE"), Opacity = 0.35, IsHitTestVisible = false };
                Canvas.SetLeft(selectionShape, rect.Left); Canvas.SetTop(selectionShape, rect.Top);
                overlay.Children.Add(selectionShape);
            }

            if (!_simulator.IsRunning && _activeTab is { CadImportUnconnectedTerminals.Count: > 0 })
            {
                PruneConnectedImportWarnings();
                foreach (var (compId, termId) in _activeTab.CadImportUnconnectedTerminals)
                {
                    var comp = _project.Components.FirstOrDefault(c => c.Id == compId);
                    if (comp is null) continue;
                    var p = TerminalPosition(comp, termId);
                    DrawUnconnectedTerminalWarning(p.X, p.Y);
                }
            }

            if (_resizingBoxId is Guid activeResizeId && !_simulator.IsRunning)
            {
                var activeBox = _project.Components.FirstOrDefault(c => c.Id == activeResizeId);
                if (activeBox is { Kind: ComponentKind.DrawEllipse })
                {
                    var origW = _resizingBoxStartWidth > 0 ? _resizingBoxStartWidth : 70;
                    var origH = _resizingBoxStartHeight > 0 ? _resizingBoxStartHeight : 50;
                    var ghost = new Ellipse { Width = origW, Height = origH, Stroke = Brush(_darkTheme ? "#94A3B8" : "#64748B"), StrokeThickness = 1.3, StrokeDashArray = new DoubleCollection { 4, 3 }, Opacity = 0.35, IsHitTestVisible = false };
                    Canvas.SetLeft(ghost, activeBox.X - origW / 2.0); Canvas.SetTop(ghost, activeBox.Y - origH / 2.0);
                    overlay.Children.Add(ghost);
                    var curW = activeBox.CustomWidth > 0 ? activeBox.CustomWidth : origW;
                    var curH = activeBox.CustomHeight > 0 ? activeBox.CustomHeight : origH;
                    var area = Math.PI * (curW / 2.0) * (curH / 2.0);
                    var badge = new Border { Background = Brush(_darkTheme ? "#CC1E242E" : "#E6FFFFFF"), BorderBrush = Brush(_darkTheme ? "#475569" : "#CBD5E1"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 3), IsHitTestVisible = false, Child = new TextBlock { Text = L("Ellipse_Measure", curW, curH, area), FontSize = FontSizeForZoom(11), Foreground = Brush(_darkTheme ? "#F8FAFC" : "#1E293B") } };
                    Canvas.SetLeft(badge, _cursorPosition.X + 14 / _zoom); Canvas.SetTop(badge, _cursorPosition.Y + 14 / _zoom);
                    overlay.Children.Add(badge);
                }
            }

            if (_simulator.IsRunning && _probeMode)
            {
                Point? ptA = null;
                if (_probeA is { } aRef && _project.Components.FirstOrDefault(c => c.Id == aRef.ComponentId) is { } compA)
                { ptA = TerminalPosition(compA, aRef.TerminalId); DrawProbePin(ptA.Value, "#EF4444"); }
                var secondRef = _probeB ?? (_probeA is not null ? _hoverTerminal : null);
                if (ptA is not null && secondRef is { } bRef && _project.Components.FirstOrDefault(c => c.Id == bRef.ComponentId) is { } compB)
                {
                    var pB = TerminalPosition(compB, bRef.TerminalId);
                    DrawProbePin(pB, "#1E293B");
                    var aConnected = _simulator.IsTerminalConnectedToSource(_project, _probeA!.Value.ComponentId, _probeA.Value.TerminalId);
                    var bConnected = _simulator.IsTerminalConnectedToSource(_project, bRef.ComponentId, bRef.TerminalId);
                    var voltageText = (aConnected && bConnected)
                        ? $"{_simulator.GetVoltageBetween(_probeA.Value.ComponentId, _probeA.Value.TerminalId, bRef.ComponentId, bRef.TerminalId):0.0} V"
                        : "—";
                    var badge = new Border { Background = Brush(_darkTheme ? "#0F172A" : "#FFFFFF"), BorderBrush = Brush("#3B82F6"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 3), IsHitTestVisible = false, Child = new TextBlock { Text = voltageText, FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Brush(_darkTheme ? "#F8FAFC" : "#0F172A"), Tag = "NoZoom" } };
                    Canvas.SetLeft(badge, pB.X + 12); Canvas.SetTop(badge, pB.Y - 22);
                    overlay.Children.Add(badge);
                }
            }

            // Simulation highlights / sparks live on the overlay as well. They are kept in a
            // separate list so a lightweight overlay redraw does not drop them.
            if (OverlayCanvas is not null)
            {
                foreach (var control in _simDynamicVisuals)
                    if (!OverlayCanvas.Children.Contains(control))
                        OverlayCanvas.Children.Add(control);
            }
        }
        finally { _overlayDrawing = false; }
    }

    private string GetComponentColor(ComponentModel c)
    {
        if (!_simulator.IsRunning) return _darkTheme ? "#FFFFFF" : "#000000";

        var energizedColor = _darkTheme ? "#EF4444" : "#DC2626";
        var inactiveLoadColor = _darkTheme ? "#CBD5E1" : "#64748B";
        var idleElementColor = _darkTheme ? "#E2E8F0" : "#334155";

        if (c.Kind is ComponentKind.Coil or ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay or ComponentKind.Lamp or ComponentKind.BlinkingLamp or ComponentKind.Bell or ComponentKind.Siren or ComponentKind.Motor or ComponentKind.DcMotor or ComponentKind.AcMotor or ComponentKind.AcMotor1P or ComponentKind.AcMotorStarDelta)
            return _simulator.IsEnergized(c.Id) ? energizedColor : inactiveLoadColor;
        if (c.Kind is ComponentKind.AcSupply or ComponentKind.Supply24V)
            return _simulator.IsEnergized(c.Id) ? energizedColor : inactiveLoadColor;
        if (_simulator.IsEnergized(c.Id)) return energizedColor;
        return idleElementColor;
    }

    
    private void DrawGrid()
    {
        var width = Math.Max(1500, double.IsNaN(SchematicCanvas.Width) ? 0 : SchematicCanvas.Width);
        var height = Math.Max(1000, double.IsNaN(SchematicCanvas.Height) ? 0 : SchematicCanvas.Height);
        var brush = Brush(_darkTheme ? "#4C566A" : "#CBD5E1");
        _gridLayer = new GridLayer(width, height, brush, 0.65, GridSize);
        _gridLayer.SetZoom(_zoom);
        SchematicCanvas.Children.Add(_gridLayer);
        var frame = new Rectangle { Width = width, Height = height, Stroke = Brush(_darkTheme ? "#3B4252" : "#334155"), StrokeThickness = 2, Fill = Brushes.Transparent, IsHitTestVisible = false };
        Canvas.SetLeft(frame, 0); Canvas.SetTop(frame, 0); SchematicCanvas.Children.Add(frame);
    }

    private static void AppendDistinctPoint(List<Point> points, Point point)
    {
        if (points.Count == 0 || Len(points[^1] - point) > 0.5)
            points.Add(point);
    }

    private static Point? GetOrthogonalBend(Point from, Point to, bool? preferHorizontalFirst = null)
    {
        var dx = Math.Abs(to.X - from.X);
        var dy = Math.Abs(to.Y - from.Y);
        if (dx < 0.5 || dy < 0.5) return null;

        // The elbow follows the dominant direction of the cursor movement,
        // unless the drag has already fixed the direction of the first bend.
        var horizontalFirst = preferHorizontalFirst ?? (dx >= dy);
        return horizontalFirst
            ? new Point(to.X, from.Y)
            : new Point(from.X, to.Y);
    }

    private List<Point> BuildWirePath(Point start, Point end, IEnumerable<Point>? waypoints, bool? preferHorizontalFirst = null)
    {
        var points = new List<Point> { start };
        if (waypoints is not null)
        {
            foreach (var waypoint in waypoints)
            {
                var waypointBend = GetOrthogonalBend(points[^1], waypoint);
                if (waypointBend is Point waypointElbow) AppendDistinctPoint(points, waypointElbow);
                AppendDistinctPoint(points, waypoint);
            }
        }

        var finalBend = GetOrthogonalBend(points[^1], end, preferHorizontalFirst);
        if (finalBend is Point finalElbow) AppendDistinctPoint(points, finalElbow);
        AppendDistinctPoint(points, end);

        // Collapse every collinear run, including a reversal, so changing the
        // route direction cannot leave a short retraced tail behind.
        for (var i = points.Count - 2; i > 0; i--)
        {
            var a = points[i - 1];
            var b = points[i];
            var c = points[i + 1];
            var sameX = Math.Abs(a.X - b.X) < 0.5 && Math.Abs(b.X - c.X) < 0.5;
            var sameY = Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(b.Y - c.Y) < 0.5;
            if (sameX || sameY)
                points.RemoveAt(i);
        }
        return points;
    }

    private Point GetTerminalStub(ComponentModel? comp, Point terminalPos, Point otherPos, List<Rect> obstacles)
    {
        if (comp is null || comp.Kind == ComponentKind.WireJunction)
            return terminalPos;

        var dx = terminalPos.X - comp.X;
        var dy = terminalPos.Y - comp.Y;
        if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5)
            return terminalPos;

        // Если вторая точка почти вплотную — выходим напрямую без лишнего колена
        if (Len(terminalPos - otherPos) < 25)
            return terminalPos;

        var stub = Math.Abs(dy) >= Math.Abs(dx)
            ? new Point(terminalPos.X, Snap(terminalPos.Y + Math.Sign(dy) * GridSize))
            : new Point(Snap(terminalPos.X + Math.Sign(dx) * GridSize), terminalPos.Y);

        // Если точка выхода попадает в корпус другого элемента — остаёмся на клемме
        if (obstacles.Any(r => r.Contains(stub)))
            return terminalPos;

        return stub;
    }

    private List<Point> BuildWirePathAvoidingElements(Point start, Point end, Guid startId, Guid endId, Guid? ignoreWireId = null)
    {
        var bodyObstacles = new List<Rect>();
        foreach (var c in _project.Components)
        {
            if (c.Kind == ComponentKind.WireJunction) continue;

            var poles = c.Kind switch
            {
                ComponentKind.Breaker1PN or ComponentKind.Breaker2P or ComponentKind.Rcd1PN or ComponentKind.Contactor2P => 2,
                ComponentKind.Breaker3P or ComponentKind.Contactor3P or ComponentKind.ThermalRelay => 3,
                ComponentKind.Breaker3PN or ComponentKind.Rcd3PN or ComponentKind.Contactor4P or ComponentKind.SurgeProtector3PN => 4,
                _ => 1
            };

            var poleHalf = poles > 1 ? ComponentTerminals.PoleSpacing * (poles - 1) / 2.0 : 0.0;
            if (c.Id == startId || c.Id == endId)
            {
                // Защищаем сам корпус подключаемых элементов и их остальные клеммы
                bodyObstacles.Add(new Rect(c.X - (poleHalf + 16), c.Y - 20, (poleHalf + 16) * 2, 40));
                foreach (var term in ComponentTerminals.Get(c))
                {
                    var tp = TerminalPosition(c, term.Id);
                    if (Len(tp - start) < 1.5 || Len(tp - end) < 1.5) continue;
                    bodyObstacles.Add(new Rect(tp.X - 5, tp.Y - 5, 10, 10));
                }
            }
            else
            {
                var rect = new Rect(c.X - (poleHalf + 26), c.Y - 24, (poleHalf + 26) * 2, 48);
                if (endId != Guid.Empty || !rect.Contains(end))
                    bodyObstacles.Add(rect);
            }
        }

        var hWires = new List<(double Y, double X1, double X2)>();
        var vWires = new List<(double X, double Y1, double Y2)>();
        var startComp = _project.Components.FirstOrDefault(c => c.Id == startId);
        var endComp = _project.Components.FirstOrDefault(c => c.Id == endId);
        var routeStart = GetTerminalStub(startComp, start, end, bodyObstacles);
        var routeEnd = GetTerminalStub(endComp, end, start, bodyObstacles);

        var xs = new List<double>
        {
            start.X, end.X, routeStart.X, routeEnd.X,
            Snap(routeStart.X - 10), Snap(routeStart.X + 10),
            Snap(routeEnd.X - 10), Snap(routeEnd.X + 10)
        };
        var ys = new List<double>
        {
            start.Y, end.Y, routeStart.Y, routeEnd.Y,
            Snap(routeStart.Y - 10), Snap(routeStart.Y + 10),
            Snap(routeEnd.Y - 10), Snap(routeEnd.Y + 10)
        };

        foreach (var r in bodyObstacles)
        {
            xs.Add(Snap(r.Left - 10)); xs.Add(Snap(r.Right + 10));
            ys.Add(Snap(r.Top - 10)); ys.Add(Snap(r.Bottom + 10));
        }

        foreach (var wire in _project.Wires)
        {
            if (ignoreWireId is Guid skipId && wire.Id == skipId) continue;
            var a = _project.Components.FirstOrDefault(c => c.Id == wire.StartComponentId);
            var b = _project.Components.FirstOrDefault(c => c.Id == wire.EndComponentId);
            if (a is null || b is null) continue;

            var route = BuildWirePath(
                TerminalPosition(a, wire.StartTerminalId),
                TerminalPosition(b, wire.EndTerminalId),
                wire.Waypoints?.Select(p => new Point(p.X, p.Y)));

            for (var i = 1; i < route.Count; i++)
            {
                var p1 = route[i - 1];
                var p2 = route[i];
                if (Math.Abs(p1.Y - p2.Y) < 0.5)
                {
                    hWires.Add((p1.Y, Math.Min(p1.X, p2.X), Math.Max(p1.X, p2.X)));
                    ys.Add(Snap(p1.Y - 10)); ys.Add(Snap(p1.Y + 10));
                    xs.Add(Snap(p1.X)); xs.Add(Snap(p2.X));
                }
                else if (Math.Abs(p1.X - p2.X) < 0.5)
                {
                    vWires.Add((p1.X, Math.Min(p1.Y, p2.Y), Math.Max(p1.Y, p2.Y)));
                    xs.Add(Snap(p1.X - 10)); xs.Add(Snap(p1.X + 10));
                    ys.Add(Snap(p1.Y)); ys.Add(Snap(p2.Y));
                }
            }
        }

        static List<double> UniqueSorted(List<double> raw)
        {
            raw.Sort();
            var list = new List<double>(raw.Count);
            foreach (var v in raw)
                if (list.Count == 0 || Math.Abs(v - list[^1]) > 0.5)
                    list.Add(v);
            return list;
        }

        xs = UniqueSorted(xs);
        ys = UniqueSorted(ys);

        var width = xs.Count;
        var height = ys.Count;
        var startX = xs.FindIndex(x => Math.Abs(x - routeStart.X) < 0.6);
        var startY = ys.FindIndex(y => Math.Abs(y - routeStart.Y) < 0.6);
        var endX = xs.FindIndex(x => Math.Abs(x - routeEnd.X) < 0.6);
        var endY = ys.FindIndex(y => Math.Abs(y - routeEnd.Y) < 0.6);
        if (startX < 0 || startY < 0 || endX < 0 || endY < 0)
            return BuildWirePath(start, end, null);

        var startIdx = startX + startY * width;
        var endIdx = endX + endY * width;
        var total = width * height;

        // 0 = старт, 1 = горизонтально, 2 = вертикально
        var dist = new double[total * 3];
        var prevState = new int[total * 3];
        Array.Fill(dist, double.PositiveInfinity);
        Array.Fill(prevState, -1);

        var queue = new PriorityQueue<int, double>();
        var startState = startIdx * 3;
        dist[startState] = 0;
        queue.Enqueue(startState, 0);

        int bestEndState = -1;
        double bestEndCost = double.PositiveInfinity;

        while (queue.TryDequeue(out var state, out var cost))
        {
            if (cost > dist[state] + 0.001) continue;
            var node = state / 3;
            var dir = state % 3;

            if (node == endIdx)
            {
                bestEndState = state;
                bestEndCost = cost;
                break;
            }

            var cx = node % width;
            var cy = node / width;
            var a = new Point(xs[cx], ys[cy]);

            void TryNeighbor(int nx, int ny, int nextDir)
            {
                if (nx < 0 || nx >= width || ny < 0 || ny >= height) return;
                var nextNode = nx + ny * width;
                var b = new Point(xs[nx], ys[ny]);

                if (bodyObstacles.Any(r => SegmentCrossesRect(a, b, r, routeStart, routeEnd))) return;

                var stepCost = Len(b - a);
                if (dir != 0 && dir != nextDir)
                    stepCost += 60.0; // штраф за лишний поворот (убирает зигзаги)

                if (nextDir == 1)
                {
                    var x1 = Math.Min(a.X, b.X);
                    var x2 = Math.Max(a.X, b.X);
                    var y = a.Y;
                    foreach (var hw in hWires)
                    {
                        var dy = Math.Abs(hw.Y - y);
                        var overlap = Math.Min(x2, hw.X2) - Math.Max(x1, hw.X1);
                        if (dy < 4.0 && overlap > 1.0)
                        {
                            var touchingEndpointOnly = (Len(a - routeStart) < 1 && x2 - x1 <= 6) || (Len(b - routeEnd) < 1 && x2 - x1 <= 6);
                            if (!touchingEndpointOnly) stepCost += 5000.0;
                        }
                        else if (dy < 9.5 && overlap > 1.0)
                        {
                            // Коридор: держим параллельные провода минимум в 1 клетку (10 px) друг от друга
                            stepCost += 25.0;
                        }
                    }
                    foreach (var vw in vWires)
                    {
                        if (vw.X > x1 + 1.0 && vw.X < x2 - 1.0 && y > vw.Y1 + 1.0 && y < vw.Y2 - 1.0)
                            stepCost += 30.0; // допустимое пересечение под 90°
                    }
                }
                else
                {
                    var y1 = Math.Min(a.Y, b.Y);
                    var y2 = Math.Max(a.Y, b.Y);
                    var x = a.X;
                    foreach (var vw in vWires)
                    {
                        var dx = Math.Abs(vw.X - x);
                        var overlap = Math.Min(y2, vw.Y2) - Math.Max(y1, vw.Y1);
                        if (dx < 4.0 && overlap > 1.0)
                        {
                            var touchingEndpointOnly = (Len(a - routeStart) < 1 && y2 - y1 <= 6) || (Len(b - routeEnd) < 1 && y2 - y1 <= 6);
                            if (!touchingEndpointOnly) stepCost += 5000.0;
                        }
                        else if (dx < 9.5 && overlap > 1.0)
                        {
                            stepCost += 25.0;
                        }
                    }
                    foreach (var hw in hWires)
                    {
                        if (hw.Y > y1 + 1.0 && hw.Y < y2 - 1.0 && x > hw.X1 + 1.0 && x < hw.X2 - 1.0)
                            stepCost += 30.0; // допустимое пересечение под 90°
                    }
                }

                var nextState = nextNode * 3 + nextDir;
                var nextCost = cost + stepCost;
                if (nextCost < dist[nextState])
                {
                    dist[nextState] = nextCost;
                    prevState[nextState] = state;
                    queue.Enqueue(nextState, nextCost);
                }
            }

            TryNeighbor(cx - 1, cy, 1);
            TryNeighbor(cx + 1, cy, 1);
            TryNeighbor(cx, cy - 1, 2);
            TryNeighbor(cx, cy + 1, 2);
        }

        if (bestEndState < 0 || double.IsPositiveInfinity(bestEndCost))
            return BuildWirePath(start, end, null);

        var path = new List<Point>();
        for (var s = bestEndState; s >= 0; s = prevState[s])
        {
            var node = s / 3;
            path.Add(node == startIdx ? routeStart : node == endIdx ? routeEnd : new Point(xs[node % width], ys[node / width]));
            if (node == startIdx) break;
        }
        path.Reverse();

        if (Len(routeStart - start) > 0.5) path.Insert(0, start);
        if (Len(routeEnd - end) > 0.5) path.Add(end);

        for (var i = path.Count - 2; i > 0; i--)
        {
            var a = path[i - 1]; var b = path[i]; var c = path[i + 1];
            if ((Math.Abs(a.X - b.X) < 0.5 && Math.Abs(b.X - c.X) < 0.5) ||
                (Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(b.Y - c.Y) < 0.5))
                path.RemoveAt(i);
        }
        return path;
    }

    private static bool SegmentCrossesRect(Point a, Point b, Rect r, Point start, Point end)
    {
        // Если край отрезка — сама стартовая или конечная клемма, не считаем это столкновением
        if (Len(a - start) < 0.5 || Len(b - start) < 0.5 || Len(a - end) < 0.5 || Len(b - end) < 0.5)
        {
            var mid = new Point((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);
            if (!r.Contains(mid)) return false;
        }

        if (Math.Abs(a.X - b.X) < 0.5)
            return a.X > r.Left && a.X < r.Right && Math.Max(Math.Min(a.Y, b.Y), r.Top) < Math.Min(Math.Max(a.Y, b.Y), r.Bottom);
        if (Math.Abs(a.Y - b.Y) < 0.5)
            return a.Y > r.Top && a.Y < r.Bottom && Math.Max(Math.Min(a.X, b.X), r.Left) < Math.Min(Math.Max(a.X, b.X), r.Right);
        return true;
    }

    private void DrawWirePath(
        IReadOnlyList<Point> points,
        string colorHex,
        bool dashed = false,
        bool selected = false,
        bool highlighted = false,
        IReadOnlyList<(Point A, Point B)>? verticalSegments = null,
        Canvas? target = null)
    {
        if (points.Count < 2) return;
        var dash = dashed ? new DoubleCollection { 4, 3 } : null;
        var strokeColor = highlighted ? "#38BDF8" : (selected ? "#F59E0B" : colorHex);
        var thickness = highlighted ? 4.8 : (selected ? 5.0 : (dashed ? 2.0 : 2.3));
        var opacity = dashed ? 0.9 : 1.0;

        for (var i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];

            // На горизонтальных сегментах рисуем мостики в местах пересечения с вертикальными проводами
            if (!dashed && verticalSegments is { Count: > 0 } && Math.Abs(a.Y - b.Y) < 0.5)
            {
                var y = a.Y;
                var xMin = Math.Min(a.X, b.X);
                var xMax = Math.Max(a.X, b.X);
                const double jumpRadius = 4.5;

                var crossings = verticalSegments
                    .Where(v =>
                    {
                        var vx = v.A.X;
                        var vyMin = Math.Min(v.A.Y, v.B.Y);
                        var vyMax = Math.Max(v.A.Y, v.B.Y);
                        return vx > xMin + 6 && vx < xMax - 6 && y > vyMin + 6 && y < vyMax - 6;
                    })
                    .Select(v => v.A.X)
                    .Distinct()
                    .OrderBy(x => x)
                    .ToList();

                if (crossings.Count > 0)
                {
                    var curX = xMin;
                    foreach (var cx in crossings)
                    {
                        if (cx - jumpRadius < curX) continue;
                        if (cx - jumpRadius > curX + 0.5)
                            AddWireSegment(curX, y, cx - jumpRadius, y, strokeColor, dash, thickness, opacity, target);

                        var arcGeom = Geometry.Parse(FormattableString.Invariant(
                            $"M {cx - jumpRadius},{y} A {jumpRadius},{jumpRadius} 0 0,1 {cx + jumpRadius},{y}"));

                        // Подложка цветом фона под дугой, чтобы нижний провод не просвечивал
                        var maskArc = new Avalonia.Controls.Shapes.Path
                        {
                            Data = arcGeom,
                            Stroke = Brush(_darkTheme ? "#1E2127" : "#FFFFFF"),
                            StrokeThickness = thickness + 3.0,
                            ZIndex = 9,
                            IsHitTestVisible = false
                        };
                        ActiveCanvas.Children.Add(maskArc);

                        var arc = new Avalonia.Controls.Shapes.Path
                        {
                            Data = arcGeom,
                            Stroke = Brush(strokeColor),
                            StrokeThickness = thickness,
                            Opacity = opacity,
                            ZIndex = 10,
                            IsHitTestVisible = false
                        };
                        ActiveCanvas.Children.Add(arc);
                        curX = cx + jumpRadius;
                    }

                    if (xMax > curX + 0.5)
                        AddWireSegment(curX, y, xMax, y, strokeColor, dash, thickness, opacity, target);
                    continue;
                }
            }

            AddWireSegment(a.X, a.Y, b.X, b.Y, strokeColor, dash, thickness, opacity, target);
        }

        if (selected)
        {
            foreach (var pt in new[] { points[0], points[^1] })
            {
                var handle = new Ellipse
                {
                    Width = 10, Height = 10,
                    Fill = Brush("#FEF3C7"),
                    Stroke = Brush("#D97706"),
                    StrokeThickness = 1.8,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(handle, pt.X - 5);
                Canvas.SetTop(handle, pt.Y - 5);
                ActiveCanvas.Children.Add(handle);
            }
        }
        else
        {
            DrawTerminal(points[0].X, points[0].Y, false, target);
            DrawTerminal(points[^1].X, points[^1].Y, false, target);
        }
    }
    
    private void AddUprightTerminalNumber(string number, Point terminalPos, bool placeLeft = false, Canvas? target = null)
    {
        var label = new TextBlock
        {
            Text = number,
            Foreground = _darkTheme ? Brushes.White : Brushes.Black,
            FontSize = 9.5,
            FontWeight = FontWeight.SemiBold,
            Width = 16,
            TextAlignment = placeLeft ? TextAlignment.Right : TextAlignment.Left,
            RenderTransform = new ScaleTransform(1.05, 1.0),
            RenderTransformOrigin = RelativePoint.TopLeft,
            IsHitTestVisible = false
        };


        Canvas.SetLeft(label, placeLeft ? terminalPos.X - 23 : terminalPos.X + 7);
        Canvas.SetTop(label, terminalPos.Y - 6.5);
        (target ?? ActiveCanvas).Children.Add(label);
    }

    private void DrawCurrentFlowDots(IReadOnlyList<Point> points, Guid wireId, bool isDc, ICollection<Control> target)
    {
        const double spacing = 24;
        const double inset = 6;
        var segments = new List<(Point Start, Point End, double Length)>();
        var totalLength = 0.0;
        for (var i = 0; i < points.Count - 1; i++)
        {
            var delta = points[i + 1] - points[i];
            var length = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
            if (length < 0.01) continue;
            segments.Add((points[i], points[i + 1], length));
            totalLength += length;
        }
        if (totalLength <= inset * 2) return;

        for (var distance = inset; distance < totalLength - inset; distance += spacing)
        {
            var dot = new Ellipse
            {
                Width = 4.5, Height = 4.5, Fill = Brush("#FACC15"),
                Stroke = Brush("#854D0E"), StrokeThickness = 0.8,
                IsHitTestVisible = false
            };
            target.Add(dot);
            _currentFlowDots.Add(new CurrentFlowDotVisual(dot, segments, totalLength, distance, wireId, isDc));
        }

        UpdateCurrentFlowDots();
    }

    private void UpdateCurrentFlowDots()
    {
        const double spacing = 24;
        const double inset = 6;
        var dcPhase = _currentDotOffset % spacing;
        var acOscillation = Math.Sin(_acFlowPhase) * (spacing * 0.42);

        foreach (var flowDot in _currentFlowDots)
        {
            double distance;
            if (flowDot.IsDc)
            {
                if (flowDot.TotalLength < spacing + inset * 2)
                {
                    var span = Math.Max(0.1, flowDot.TotalLength - inset * 2);
                    distance = inset + (flowDot.BaseDistance - inset + dcPhase) % span;
                }
                else
                {
                    distance = flowDot.BaseDistance + dcPhase;
                    if (distance >= flowDot.TotalLength - inset)
                    {
                        flowDot.Element.IsVisible = false;
                        continue;
                    }
                }
            }
            else
            {
                // Переменный ток: колебание туда-сюда вокруг исходной позиции
                distance = flowDot.BaseDistance + acOscillation;
                if (distance < inset || distance >= flowDot.TotalLength - inset)
                {
                    flowDot.Element.IsVisible = false;
                    continue;
                }
            }

            flowDot.Element.IsVisible = true;
            var forward = _simulator.IsCurrentFlowForward(flowDot.WireId);
            var pathDistance = forward ? distance : flowDot.TotalLength - distance;
            var remaining = pathDistance;
            var lastSegmentIndex = flowDot.Segments.Count - 1;
            for (var i = 0; i < flowDot.Segments.Count; i++)
            {
                var segment = flowDot.Segments[i];
                if (remaining <= segment.Length || i == lastSegmentIndex)
                {
                    var t = Math.Clamp(remaining / segment.Length, 0.0, 1.0);
                    Canvas.SetLeft(flowDot.Element, segment.Start.X + (segment.End.X - segment.Start.X) * t - 2.25);
                    Canvas.SetTop(flowDot.Element, segment.Start.Y + (segment.End.Y - segment.Start.Y) * t - 2.25);
                    break;
                }
                remaining -= segment.Length;
            }
        }
    }

    private void UpdateBlinkingLampVisuals()
    {
        foreach (var lamp in _blinkingLampVisuals)
        {
            var lampOn = _blinkOn && _simulator.IsEnergized(lamp.ComponentId);
            var stroke = lampOn ? lamp.OnStroke : lamp.OffStroke;
            lamp.Halo.IsVisible = lampOn;
            lamp.Bulb.Stroke = stroke;
            lamp.Bulb.Fill = lampOn ? lamp.OnStroke : Brushes.Transparent;
            foreach (var line in lamp.Lines)
                line.Stroke = stroke;
            lamp.SignalLine.Stroke = stroke;
        }
    }

    private string FormatTimerText(ComponentModel c)
    {
        if (_simulator.IsRunning && _simulator.GetTimerRemainingSeconds(c) is double rem && rem > 0.005)
        {
            return rem >= 60
                ? TimeSpan.FromSeconds(rem).ToString(@"m\:ss\.f")
                : $"{rem:0.0}s";
        }

        return c.Kind switch
        {
            ComponentKind.TimerOnDelay => $"{c.DelayOnSeconds:0.#}s",
            ComponentKind.TimerOffDelay => $"{c.DelayOffSeconds:0.#}s",
            _ => (c.EnableTon, c.EnableTof) switch
            {
                (true, true) => $"{c.DelayOnSeconds:0.#}/{c.DelayOffSeconds:0.#}s",
                (true, false) => $"TON {c.DelayOnSeconds:0.#}s",
                (false, true) => $"TOF {c.DelayOffSeconds:0.#}s",
                _ => "0s"
            }
        };
    }

    private void UpdateTimerBadgeVisuals()
    {
        foreach (var item in _timerBadgeVisuals)
        {
            item.Label.Text = FormatTimerText(item.Timer);
            item.Label.Foreground = _simulator.IsRunning && _simulator.IsTimerOutputActive(item.Timer.Id)
                ? Brush(_darkTheme ? "#EF4444" : "#DC2626")
                : Brush(_darkTheme ? "#E2E8F0" : "#334155");
        }
    }


     private sealed record CurrentFlowDotVisual(
        Ellipse Element,
        IReadOnlyList<(Point Start, Point End, double Length)> Segments,
        double TotalLength,
        double BaseDistance,
        Guid WireId,
        bool IsDc);

    private bool IsCurrentFlowWire(WireModel wire)
    {
        return _simulator.IsWireCarryingCurrent(wire.Id);
    }

    private void DrawShortCircuitSpark(Point center, ICollection<Control> target)
    {
        var glow = new Ellipse
        {
            Width = 24, Height = 24, Fill = Brush("#FDE047"), Opacity = 0.35,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(glow, center.X - 12); Canvas.SetTop(glow, center.Y - 12);
        target.Add(glow);
        var spark = new Polygon
        {
            Points = new PointCollection
            {
                new(center.X, center.Y - 11), new(center.X + 3, center.Y - 4),
                new(center.X + 9, center.Y - 6), new(center.X + 5, center.Y),
                new(center.X + 10, center.Y + 3), new(center.X + 2, center.Y + 4),
                new(center.X, center.Y + 11), new(center.X - 3, center.Y + 4),
                new(center.X - 9, center.Y + 6), new(center.X - 5, center.Y),
                new(center.X - 10, center.Y - 3), new(center.X - 2, center.Y - 4)
            },
            Fill = Brush("#FACC15"), Stroke = Brush("#EA580C"), StrokeThickness = 1.5,
            IsHitTestVisible = false
        };
        target.Add(spark);
    }

    private void AddWireSegment(double x1, double y1, double x2, double y2, string colorHex, DoubleCollection? dash, double thickness, double opacity, Canvas? target = null)
    {
        (target ?? ActiveCanvas).Children.Add(new Line { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2), Stroke = Brush(colorHex), StrokeThickness = thickness, StrokeDashArray = dash, Opacity = opacity, IsHitTestVisible = false });
    }

    private static void PopulateCadImportUnconnectedTerminals(ProjectTab tab)
    {
        tab.CadImportUnconnectedTerminals.Clear();
        var connected = new HashSet<(Guid ComponentId, string TerminalId)>();

        foreach (var wire in tab.Project.Wires)
        {
            connected.Add((wire.StartComponentId, wire.StartTerminalId));
            connected.Add((wire.EndComponentId, wire.EndTerminalId));
        }

        foreach (var comp in tab.Project.Components)
        {
            if (comp.Kind == ComponentKind.WireJunction) continue;
            foreach (var term in ComponentTerminals.Get(comp))
            {
                if (!connected.Contains((comp.Id, term.Id)))
                    tab.CadImportUnconnectedTerminals.Add((comp.Id, term.Id));
            }
        }
    }

    private void PruneConnectedImportWarnings()
    {
        if (_activeTab is null || _activeTab.CadImportUnconnectedTerminals.Count == 0) return;

        var existingIds = _project.Components.Select(c => c.Id).ToHashSet();
        var wired = new HashSet<(Guid ComponentId, string TerminalId)>();
        foreach (var wire in _project.Wires)
        {
            wired.Add((wire.StartComponentId, wire.StartTerminalId));
            wired.Add((wire.EndComponentId, wire.EndTerminalId));
        }

        _activeTab.CadImportUnconnectedTerminals.RemoveWhere(item =>
            !existingIds.Contains(item.ComponentId) || wired.Contains(item));
    }

    private (double Opacity, double RingScale) GetImportWarningAnimationState()
    {
        if (_activeTab?.ImportWarningShownUtc is not DateTime startedAt)
            return (0, 1);

        var elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;
        const double holdSeconds = 5.0;
        const double fadeSeconds = 1.2;

        if (elapsed >= holdSeconds + fadeSeconds)
        {
            _importWarningTimer.Stop();
            if (_activeTab is not null)
            {
                _activeTab.CadImportUnconnectedTerminals.Clear();
                _activeTab.ImportWarningShownUtc = null;
            }
            return (0, 1);
        }

        var fade = elapsed <= holdSeconds
            ? 1.0
            : Math.Clamp(1.0 - (elapsed - holdSeconds) / fadeSeconds, 0.0, 1.0);

        var pulse = 0.5 + 0.5 * Math.Sin(elapsed * Math.PI * 2.6);
        var opacity = (0.45 + 0.55 * pulse) * fade;
        var ringScale = 0.95 + 0.30 * pulse;
        return (opacity, ringScale);
    }

    private void UpdateImportWarningAnimation()
    {
        if (_activeTab is null ||
            _activeTab.ImportWarningShownUtc is not DateTime startedAt ||
            _activeTab.CadImportUnconnectedTerminals.Count == 0)
        {
            _importWarningTimer.Stop();
            return;
        }

        var elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;
        if (elapsed >= 6.2)
        {
            _importWarningTimer.Stop();
            _activeTab.CadImportUnconnectedTerminals.Clear();
            _activeTab.ImportWarningShownUtc = null;
            Redraw();
            return;
        }

        var (opacity, ringScale) = GetImportWarningAnimationState();
        foreach (var visual in _importWarningVisuals)
            visual.Opacity = opacity;

        foreach (var ring in _importWarningRings)
        {
            if (ring.RenderTransform is ScaleTransform st)
            {
                st.ScaleX = ringScale;
                st.ScaleY = ringScale;
            }
        }
    }

    private void DrawUnconnectedTerminalWarning(double x, double y)
    {
        var (opacity, ringScale) = GetImportWarningAnimationState();

        var ring = new Ellipse
        {
            Width = 13,
            Height = 13,
            Stroke = Brush("#F59E0B"),
            StrokeThickness = 1.6,
            Fill = Brushes.Transparent,
            Opacity = opacity,
            RenderTransform = new ScaleTransform(ringScale, ringScale),
            RenderTransformOrigin = RelativePoint.Center,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(ring, x - 6.5);
        Canvas.SetTop(ring, y - 6.5);
        ActiveCanvas.Children.Add(ring);
        _importWarningVisuals.Add(ring);
        _importWarningRings.Add(ring);

        var badge = new Ellipse
        {
            Width = 11,
            Height = 11,
            Fill = Brush("#F59E0B"),
            Stroke = Brush("#78350F"),
            StrokeThickness = 0.8,
            Opacity = opacity,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(badge, x + 5);
        Canvas.SetTop(badge, y - 14);
        ActiveCanvas.Children.Add(badge);
        _importWarningVisuals.Add(badge);

        var mark = new TextBlock
        {
            Text = "!",
            Foreground = Brushes.White,
            FontSize = 8.5,
            FontWeight = FontWeight.Bold,
            Width = 11,
            TextAlignment = TextAlignment.Center,
            Opacity = opacity,
            Tag = "NoZoom",
            IsHitTestVisible = false
        };
        Canvas.SetLeft(mark, x + 5);
        Canvas.SetTop(mark, y - 14.5);
        ActiveCanvas.Children.Add(mark);
        _importWarningVisuals.Add(mark);
    }
    private void DrawTerminal(double x, double y, bool highlight = false, Canvas? target = null)
    {
        var canvas = target ?? ActiveCanvas;
        if (highlight)
        {
            var glow = new Ellipse
            {
                Width = 18, Height = 18, Fill = Brush("#BFDBFE"), Opacity = 0.6,
                Stroke = Brush("#60A5FA"), StrokeThickness = 1.2, IsHitTestVisible = false
            };
            Canvas.SetLeft(glow, x - 9); Canvas.SetTop(glow, y - 9); canvas.Children.Add(glow);
            var core = new Ellipse { Width = 7, Height = 7, Fill = Brush("#1D4ED8"), IsHitTestVisible = false };
            Canvas.SetLeft(core, x - 3.5); Canvas.SetTop(core, y - 3.5); canvas.Children.Add(core);
        }
        else
        {
            var dot = new Ellipse { Width = 5.5, Height = 5.5, Fill = Brush("#2563EB"), IsHitTestVisible = false };
            Canvas.SetLeft(dot, x - 2.75); Canvas.SetTop(dot, y - 2.75); canvas.Children.Add(dot);
        }
    }

    private void DrawProbePin(Point p, string colorHex)
    {
        var ring = new Ellipse
        {
            Width = 14, Height = 14,
            Fill = Brush(colorHex),
            Stroke = Brushes.White,
            StrokeThickness = 2,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(ring, p.X - 7);
        Canvas.SetTop(ring, p.Y - 7);
        ActiveCanvas.Children.Add(ring);
    }

    private void DrawBatchTerminal(Point point, bool isTarget, Canvas? target = null)
    {
        var canvas = target ?? ActiveCanvas;
        var stroke = Brush(isTarget ? "#D97706" : "#16A34A");
        var ring = new Ellipse
        {
            Width = 16, Height = 16,
            Fill = Brush(isTarget ? "#FDE68A" : "#BBF7D0"),
            Stroke = stroke, StrokeThickness = 1.2, IsHitTestVisible = false
        };
        Canvas.SetLeft(ring, point.X - 8);
        Canvas.SetTop(ring, point.Y - 8);
        canvas.Children.Add(ring);

        var core = new Ellipse { Width = 6, Height = 6, Fill = stroke, IsHitTestVisible = false };
        Canvas.SetLeft(core, point.X - 3);
        Canvas.SetTop(core, point.Y - 3);
        canvas.Children.Add(core);
    }

    private void DrawSelectionHandle(Point pt)
    {
        var handle = new Ellipse
        {
            Width = 9, Height = 9,
            Fill = Brush("#FEF3C7"), Stroke = Brush("#D97706"),
            StrokeThickness = 1.6, IsHitTestVisible = false
        };
        Canvas.SetLeft(handle, pt.X - 4.5);
        Canvas.SetTop(handle, pt.Y - 4.5);
        ActiveCanvas.Children.Add(handle);
    }

    private void DrawResizeHandle(Point pt, double angleDegrees = 45)
    {
        var rad = angleDegrees * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        Point Rotate(double x, double y) =>
            new(pt.X + x * cos - y * sin, pt.Y + x * sin + y * cos);

        var triangle = new Polygon
        {
            Points = new PointCollection
            {
                Rotate(5.0, 0.0),
                Rotate(-4.0, -4.5),
                Rotate(-4.0, 4.5)
            },
            Fill = Brush("#FEF3C7"),
            Stroke = Brush("#D97706"),
            StrokeThickness = 1.6,
            StrokeJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
        ActiveCanvas.Children.Add(triangle);
    }

    private (double Width, double Height) GetTextSize(ComponentModel text)
    {
        var zoomFactor = Math.Clamp(Math.Pow(_zoom, -0.25), 0.78, 1.32);
        var fontSize = Math.Clamp(text.FontSize > 0 ? text.FontSize : 13, 6, 96) * zoomFactor;
        var lines = (string.IsNullOrWhiteSpace(text.Tag) ? L("Tool_Text_Default") : text.Tag).Split('\n');
        var charsPerLine = Math.Max(1, (int)Math.Floor(260.0 / Math.Max(1.0, fontSize * 0.55)));
        var lineCount = lines.Sum(line => Math.Max(1, (int)Math.Ceiling(line.Length / (double)charsPerLine)));
        var maxChars = lines.Max(line => line.Length);
        var width = Math.Clamp(maxChars * fontSize * 0.55, 40, 260);
        return (width, lineCount * fontSize * 1.3);
    }

    private Point GetTextResizeHandle(ComponentModel text)
    {
        var (width, height) = GetTextSize(text);
        return new Point(text.X + width + 8, text.Y - 8 + height + 8);
    }

    private void DrawComponent(ComponentModel c, IBrush color, bool preview = false, Canvas? target = null)
    {
        var canvas = target ?? ActiveCanvas;
        var isDimmed = !preview && _simulator.IsRunning && !_simulator.IsEnergized(c.Id) && c.Kind != ComponentKind.WireJunction;
        var elementOpacity = preview ? 0.55 : (isDimmed ? 0.40 : 1.0);
        var group = new Canvas { Width = 100, Height = 64, Opacity = elementOpacity, IsHitTestVisible = false };
        var stroke = color;
        var contactClosed = c.Kind is ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P
            ? !preview && _simulator.IsRunning && _simulator.IsContactorClosed(c.Id, _project)
            : c.Kind == ComponentKind.ThermalRelay
            ? true
            : _simulator.IsRunning
                ? _simulator.GetContactClosed(c.Id, c.Kind)
            : c.Kind is ComponentKind.PushButtonNC or ComponentKind.ToggleSwitchNC or ComponentKind.LimitSwitchNC
                or ComponentKind.AuxContactNC or ComponentKind.OverloadNC or ComponentKind.ThermalRelayAuxNC
                or ComponentKind.TimerOnContactNC or ComponentKind.TimerOffContactNC;

        switch (c.Kind)
        {
            case ComponentKind.TextLabel:
            {
                if (_editingTextComponent?.Id == c.Id) break;
                if (string.IsNullOrWhiteSpace(c.Tag)) break;
                var tb = new TextBlock
                {
                    Text = c.Tag,
                    FontSize = c.FontSize > 0 ? c.FontSize : 13,
                    FontWeight = FontWeight.Medium,
                    Foreground = stroke,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 260
                };
                group.Children.Add(tb);
                Canvas.SetLeft(tb, 50);
                Canvas.SetTop(tb, 24);
                break;
            }
            case ComponentKind.DrawRectangle:
            {
                var w = c.CustomWidth > 0 ? c.CustomWidth : 80;
                var h = c.CustomHeight > 0 ? c.CustomHeight : 50;
                group.Children.Add(new Rectangle
                {
                    Width = w,
                    Height = h,
                    Stroke = stroke,
                    StrokeThickness = 1.8,
                    Fill = Brushes.Transparent
                });
                Canvas.SetLeft(group.Children[^1], 50 - w / 2.0);
                Canvas.SetTop(group.Children[^1], 32 - h / 2.0);
                break;
            }
            case ComponentKind.DrawEllipse:
            {
                var w = c.CustomWidth > 0 ? c.CustomWidth : 70;
                var h = c.CustomHeight > 0 ? c.CustomHeight : 50;
                group.Children.Add(new Ellipse
                {
                    Width = w,
                    Height = h,
                    Stroke = stroke,
                    StrokeThickness = 1.8,
                    Fill = Brushes.Transparent
                });
                Canvas.SetLeft(group.Children[^1], 50 - w / 2.0);
                Canvas.SetTop(group.Children[^1], 32 - h / 2.0);
                break;
            }
            
            case ComponentKind.DrawLine:
            {
                if (c.LinePoints is { Count: >= 2 } polyPts)
                {
                    group.Children.Add(new Polyline
                    {
                        Points = new PointCollection(polyPts.Select(p => new Point(50 + p.X, 32 + p.Y))),
                        Stroke = stroke,
                        StrokeThickness = 2.0,
                        StrokeJoin = PenLineJoin.Round,
                        StrokeLineCap = PenLineCap.Round
                    });
                }
                else
                {
                    var w = c.CustomWidth > 0 ? c.CustomWidth : 80;
                    AddLine(group, 50 - w / 2.0, 32, 50 + w / 2.0, 32, stroke, 2.0);
                }
                break;
                
            }
            case ComponentKind.PowerPhase:
            case ComponentKind.PowerNeutral:
            case ComponentKind.PowerEarth:
            case ComponentKind.PowerPhaseNeutral:
            case ComponentKind.PowerPhaseNeutralEarth:
            case ComponentKind.PowerThreePhase:
            case ComponentKind.PowerThreePhaseEarth:
            case ComponentKind.PowerThreePhaseNeutral:
            case ComponentKind.PowerThreePhaseNeutralEarth:
            case ComponentKind.PowerPlus:
            case ComponentKind.PowerMinus:
            case ComponentKind.PowerDcEarth:
                DrawPowerMarker(group, c.Kind, stroke, c.Rotation);
                break;
            case ComponentKind.Breaker1P: case ComponentKind.Breaker1PN: case ComponentKind.Breaker2P: case ComponentKind.BreakerUnifilar:
            DrawMultiPoleDevice(group, c.Kind, stroke, contactClosed, c.Tag);
                break;
            case ComponentKind.Breaker3P: case ComponentKind.Breaker3PN: case ComponentKind.Rcd1PN:
            case ComponentKind.Rcd3PN: case ComponentKind.ThermalRelay: case ComponentKind.SurgeProtector1P:
            case ComponentKind.SurgeProtector3PN:
                DrawMultiPoleDevice(group, c.Kind, stroke, contactClosed, c.Tag);
                break;
            case ComponentKind.Contactor2P:
            case ComponentKind.Contactor3P:
            case ComponentKind.Contactor4P:
                var contactorPoleCount = c.Kind == ComponentKind.Contactor2P ? 2 : c.Kind == ComponentKind.Contactor3P ? 3 : 4;
                var conductingPoles = !preview && _simulator.IsRunning
                    ? Enumerable.Range(0, contactorPoleCount).Where(p => _simulator.IsContactorPoleConducting(c.Id, p)).ToHashSet()
                    : null;
                DrawMultiPoleDevice(group, c.Kind, stroke, contactClosed, c.Tag, conductingPoles);
                break;
            
            case ComponentKind.Bell:
            {
                var bellOn = !preview && _simulator.IsRunning && _simulator.IsEnergized(c.Id);
                var bellStroke = bellOn ? Brush(_darkTheme ? "#EF4444" : "#DC2626") : stroke;
                AddLine(group, 50, 2, 50, 16, bellStroke, 2);
                AddLine(group, 50, 48, 50, 62, bellStroke, 2);
                AddLine(group, 50, 16, 50, 48, bellStroke, 2);
                group.Children.Add(new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse("M 50,16 A 16,16 0 0,1 50,48 Z"),
                    Stroke = bellStroke,
                    StrokeThickness = 2,
                    Fill = bellOn ? Brush("#DCFCE7") : Brushes.Transparent
                });
                AddLine(group, 41, 32, 50, 32, bellStroke, 1.6);
                group.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = bellStroke });
                Canvas.SetLeft(group.Children[^1], 36); Canvas.SetTop(group.Children[^1], 29);
                if (bellOn)
                {
                    group.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 71,23 Q 77,32 71,41"), Stroke = bellStroke, StrokeThickness = 1.8, Fill = Brushes.Transparent });
                    group.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 76,18 Q 84,32 76,46"), Stroke = bellStroke, StrokeThickness = 1.8, Fill = Brushes.Transparent });
                }
                break;
            }
            case ComponentKind.Siren:
            {
                var sirenOn = !preview && _simulator.IsRunning && _simulator.IsEnergized(c.Id);
                 var sirenStroke = sirenOn ? Brush(_darkTheme ? "#EF4444" : "#DC2626") : stroke;
                AddLine(group, 50, 2, 50, 18, sirenStroke, 2);
                AddLine(group, 50, 46, 50, 62, sirenStroke, 2);
                group.Children.Add(new Rectangle
                {
                    Width = 14, Height = 28,
                    Stroke = sirenStroke, StrokeThickness = 2,
                    Fill = sirenOn ? Brush("#DCFCE7") : Brushes.Transparent
                });
                Canvas.SetLeft(group.Children[^1], 42); Canvas.SetTop(group.Children[^1], 18);
                group.Children.Add(new Polygon
                {
                    Points = new PointCollection { new(56, 24), new(73, 14), new(73, 50), new(56, 40) },
                    Stroke = sirenStroke, StrokeThickness = 2,
                    Fill = sirenOn ? Brush("#DCFCE7") : Brushes.Transparent
                });
                if (sirenOn)
                {
                    group.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 78,23 Q 84,32 78,41"), Stroke = sirenStroke, StrokeThickness = 1.8, Fill = Brushes.Transparent });
                    group.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 83,18 Q 91,32 83,46"), Stroke = sirenStroke, StrokeThickness = 1.8, Fill = Brushes.Transparent });
                }
                break;
            }

            case ComponentKind.LimitSwitchNO:
            case ComponentKind.LimitSwitchNC:
                var isLimitNC = c.Kind == ComponentKind.LimitSwitchNC;
                var limitContactClosed = preview ? isLimitNC : (_simulator.IsRunning ? _simulator.GetContactClosed(c.Id, c.Kind) : isLimitNC);
                var num1 = isLimitNC ? "11" : "13";
                var num2 = isLimitNC ? "12" : "14";

                DrawContactSymbol(group, stroke, limitContactClosed, isLimitNC ? ComponentKind.AuxContactNC : ComponentKind.AuxContactNO, num1, num2, drawActuator: false);

                // Ролик концевика и шток (как на фото)
                var rollerShift = (limitContactClosed != isLimitNC) ? 3.0 : 0.0;
                group.Children.Add(new Line
                {
                    StartPoint = new Point(16 + rollerShift, 28), 
                    EndPoint = new Point(43 + rollerShift, 28),   
                    Stroke = stroke, StrokeThickness = 1.6,
                    StrokeDashArray = new DoubleCollection { 3.0, 2.0 }
                });
                group.Children.Add(new Ellipse { Width = 14, Height = 14, Stroke = stroke, StrokeThickness = 1.8, Fill = Brushes.Transparent });
                Canvas.SetLeft(group.Children[^1], 2 + rollerShift); // было 10
                Canvas.SetTop(group.Children[^1], 21);
                break;
            case ComponentKind.ToggleSwitchNO:
            case ComponentKind.ToggleSwitchNC:
                var switchNumbers = GetContactTerminalNumbers(c);
                DrawContactSymbol(group, stroke, contactClosed, c.Kind, switchNumbers.Item1, switchNumbers.Item2);
                break;
            case ComponentKind.ToggleSwitchNO_NC:
            {
                var noPosition = !preview && _simulator.IsRunning && contactClosed;
                var ncSwitchGroup = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-20, 0) };
                DrawContactSymbol(ncSwitchGroup, stroke, !noPosition, ComponentKind.AuxContactNC, "1", "2", terminalNumberX: 24);
                group.Children.Add(ncSwitchGroup);
                var noSwitchGroup = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(20, 0) };
                DrawContactSymbol(noSwitchGroup, stroke, noPosition, ComponentKind.AuxContactNO, "3", "4", terminalNumberX: 69);
                group.Children.Add(noSwitchGroup);
                break;
            }

            case ComponentKind.PushButtonNO:
            case ComponentKind.PushButtonNC:
            case ComponentKind.AuxContactNO:
            case ComponentKind.AuxContactNC:
            case ComponentKind.OverloadNC:
                var terminalNumbers = c.Kind switch
                {
                    ComponentKind.AuxContactNO => ("13", "14"),
                    ComponentKind.AuxContactNC => ("11", "12"),
                    _ => UsesSequentialContactNumbers(c) ? GetContactTerminalNumbers(c) : ("1", "2")
                };
                DrawContactSymbol(group, stroke, contactClosed, c.Kind, terminalNumbers.Item1, terminalNumbers.Item2);
                break;
            case ComponentKind.OverloadNO:
                var overloadNoBladeShift = contactClosed ? 3.0 : 0.0;
                DrawContactSymbol(group, stroke, contactClosed, ComponentKind.AuxContactNO, "97", "98", terminalNumberX: 58);
                DrawThermalRelayContactMark(group, stroke, overloadNoBladeShift);
                break;
            case ComponentKind.ThermalRelayAuxNC:
                DrawContactSymbol(group, stroke, contactClosed, ComponentKind.AuxContactNC, "95", "96", terminalNumberX: 58);
                DrawThermalRelayContactMark(group, stroke, contactClosed ? 0 : 3);
                break;
            case ComponentKind.ThermalRelayAuxNO_NC:
            {
                var tripped = !preview && _simulator.IsRunning && contactClosed;
                var ncRelayGroup = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-20, 0) };
                DrawContactSymbol(ncRelayGroup, stroke, !tripped, ComponentKind.AuxContactNC, "95", "96", terminalNumberX: 56);
                group.Children.Add(ncRelayGroup);
                var noRelayGroup = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(20, 0) };
                DrawContactSymbol(noRelayGroup, stroke, tripped, ComponentKind.AuxContactNO, "97", "98", terminalNumberX: 59);
                group.Children.Add(noRelayGroup);
                DrawThermalRelayPairMark(group, stroke, tripped ? 3 : 0);
                break;
            }
            case ComponentKind.PushButtonNO_NC:
            {
                var pressed = !preview && _simulator.IsRunning && contactClosed;
                var ncButton = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-20, 0) };
                DrawContactSymbol(ncButton, stroke, !pressed, ComponentKind.PushButtonNC, "11", "12", drawActuator: false);
                group.Children.Add(ncButton);
                var noButton = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(20, 0) };
                DrawContactSymbol(noButton, stroke, pressed, ComponentKind.PushButtonNO, "13", "14", drawActuator: false);
                group.Children.Add(noButton);
                var actuatorShift = pressed ? 3.0 : 0.0;
                group.Children.Add(new Line
                {
                    StartPoint = new Point(16 + actuatorShift, 28), // было 22
                    EndPoint = new Point(62 + actuatorShift, 28),   // было 58
                    Stroke = stroke, StrokeThickness = 1.7,
                    StrokeDashArray = new DoubleCollection { 3.0, 2.2 }, IsHitTestVisible = false
                });
                var actuatorLabel = new TextBlock
                {
                    Text = "E", Foreground = stroke, FontSize = 13,
                    FontStyle = FontStyle.Italic, IsHitTestVisible = false, Tag = "NoZoom"
                };
                Canvas.SetLeft(actuatorLabel, 6 + actuatorShift); // было 12
                Canvas.SetTop(actuatorLabel, 18);
                group.Children.Add(actuatorLabel);
                break;
            }
            case ComponentKind.ConContact:
            case ComponentKind.PushButtonCon:
            case ComponentKind.ToggleSwitchCon:
                var changeoverPressed = !preview && _simulator.IsRunning && contactClosed;
                DrawChangeoverContact(group, stroke, contactClosed, c.Kind == ComponentKind.PushButtonCon, changeoverPressed);
                break;
            case ComponentKind.CrossoverSwitch:
                DrawCrossoverSwitch(group, stroke, !preview && _simulator.IsRunning && contactClosed);
                break;
            case ComponentKind.TimerOnContactNO:
            case ComponentKind.TimerOnContactNC:
            {
                var isNc = c.Kind == ComponentKind.TimerOnContactNC;
                DrawContactSymbol(group, stroke, contactClosed,
                    isNc ? ComponentKind.AuxContactNC : ComponentKind.AuxContactNO,
                    isNc ? "5" : "7", isNc ? "6" : "8", terminalNumberX: 56);
                AddLine(group, 30, 28, 45, 28, stroke, 1.5);
                AddLine(group, 30, 31, 45, 31, stroke, 1.5);
                group.Children.Add(new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse("M 32,23 Q 24,29.5 32,36"),
                    Stroke = stroke, StrokeThickness = 1.7, Fill = Brushes.Transparent
                });
                break;
            }
            case ComponentKind.TimerOffContactNO:
            case ComponentKind.TimerOffContactNC:
            {
                var isNc = c.Kind == ComponentKind.TimerOffContactNC;
                DrawContactSymbol(group, stroke, contactClosed,
                    isNc ? ComponentKind.AuxContactNC : ComponentKind.AuxContactNO,
                    isNc ? "5" : "7", isNc ? "6" : "8", terminalNumberX: 31);
                AddLine(group, 54, 28, 69, 28, stroke, 1.5);
                AddLine(group, 54, 31, 69, 31, stroke, 1.5);
                group.Children.Add(new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse("M 67,23 Q 75,29.5 67,36"),
                    Stroke = stroke, StrokeThickness = 1.7, Fill = Brushes.Transparent
                });
                break;
            }
            case ComponentKind.TimerOnOffContactNO_NC:
            {
                var ncTimerPair = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-20, 0) };
                DrawContactSymbol(ncTimerPair, stroke, !contactClosed, ComponentKind.AuxContactNC, "5", "6", terminalNumberX: 35);
                group.Children.Add(ncTimerPair);
                var noTimerPair = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(20, 0) };
                DrawContactSymbol(noTimerPair, stroke, contactClosed, ComponentKind.AuxContactNO, "7", "8", terminalNumberX: 56);
                group.Children.Add(noTimerPair);
                group.Children.Add(new Line { StartPoint = new Point(30, 29.5), EndPoint = new Point(64, 29.5), Stroke = stroke, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 3.0, 2.2 } });
                AddLine(group, 15, 28, 30, 28, stroke, 1.5);
                AddLine(group, 15, 31, 30, 31, stroke, 1.5);
                group.Children.Add(new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse("M 13,23 Q 19,29.5 13,36 M 18,23 Q 12,29.5 18,36"),
                    Stroke = stroke, StrokeThickness = 1.6, Fill = Brushes.Transparent
                });
                break;
            }
            case ComponentKind.AuxContactNO_NC:
                var ncPair = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(-20, 0) };
                DrawContactSymbol(ncPair, stroke, !contactClosed, ComponentKind.AuxContactNC, "11", "12");
                group.Children.Add(ncPair);
                var noPair = new Canvas { Width = 100, Height = 64, RenderTransform = new TranslateTransform(20, 0) };
                DrawContactSymbol(noPair, stroke, contactClosed, ComponentKind.AuxContactNO, "13", "14");
                group.Children.Add(noPair);
                break;
            case ComponentKind.Coil:
                group.Children.Add(new Rectangle { Width = 32, Height = 24, Stroke = stroke, StrokeThickness = 2 });
                Canvas.SetLeft(group.Children[^1], 34); Canvas.SetTop(group.Children[^1], 16);
                AddLine(group, 64, 18, 36, 38, stroke, 2);
                AddLine(group, 50, 2, 50, 16, stroke, 2);
                AddLine(group, 50, 40, 50, 62, stroke, 2);
                group.Children.Add(new TextBlock { Text = "A1", Foreground = stroke, FontSize = 8});
                Canvas.SetLeft(group.Children[^1], 36); Canvas.SetTop(group.Children[^1], 18);
                group.Children.Add(new TextBlock { Text = "A2", Foreground = stroke, FontSize = 7.9 });
                Canvas.SetLeft(group.Children[^1], 53); Canvas.SetTop(group.Children[^1], 27);
                break;
            case ComponentKind.TimerOnDelay:
            case ComponentKind.TimerOffDelay:
            case ComponentKind.TimerOnOffDelay:
                AddLine(group, 50, 2, 50, 20, stroke, 2);
                AddLine(group, 50, 44, 50, 62, stroke, 2);
                group.Children.Add(new Rectangle { Width = 52, Height = 24, Stroke = stroke, StrokeThickness = 2 });
                Canvas.SetLeft(group.Children[^1], 24); Canvas.SetTop(group.Children[^1], 20);
                if (c.Kind == ComponentKind.TimerOnDelay)
                {
                    AddLine(group, 40, 20, 40, 44, stroke, 1.8);
                    AddLine(group, 24, 20, 40, 44, stroke, 1.5);
                    AddLine(group, 40, 20, 24, 44, stroke, 1.5);
                }
                else if (c.Kind == ComponentKind.TimerOffDelay)
                {
                    group.Children.Add(new Rectangle { Width = 16, Height = 24, Fill = stroke, Stroke = stroke, StrokeThickness = 1.6 });
                    Canvas.SetLeft(group.Children[^1], 24); Canvas.SetTop(group.Children[^1], 20);
                }
                else
                {
                    group.Children.Add(new Rectangle { Width = 7, Height = 24, Fill = stroke, Stroke = stroke, StrokeThickness = 1.6 });
                    Canvas.SetLeft(group.Children[^1], 24); Canvas.SetTop(group.Children[^1], 20);
                    AddLine(group, 43, 20, 43, 44, stroke, 1.8);
                    AddLine(group, 31, 20, 43, 44, stroke, 1.5);
                    AddLine(group, 43, 20, 31, 44, stroke, 1.5);
                }
                group.Children.Add(new TextBlock { Text = "A1", Foreground = stroke, FontSize = 8 });
                Canvas.SetLeft(group.Children[^1], 54); Canvas.SetTop(group.Children[^1], 4);
                group.Children.Add(new TextBlock { Text = "A2", Foreground = stroke, FontSize = 8 });
                Canvas.SetLeft(group.Children[^1], 54); Canvas.SetTop(group.Children[^1], 47);

                var timerText = preview ? "" : FormatTimerText(c);
                if (!string.IsNullOrEmpty(timerText))
                {
                    var timeBadge = new TextBlock
                    {
                        Text = timerText,
                        Foreground = _simulator.IsRunning && _simulator.IsTimerOutputActive(c.Id)
                            ? Brush(_darkTheme ? "#EF4444" : "#DC2626")
                            : stroke,
                        FontSize = 7.5,
                        FontFamily = new FontFamily("Consolas, Courier New, monospace"),
                        Width = 33,
                        TextAlignment = TextAlignment.Center,
                        Tag = "NoZoom"
                    };
                    Canvas.SetLeft(timeBadge, 42);
                    Canvas.SetTop(timeBadge, 26);
                    group.Children.Add(timeBadge);
                    if (!preview)
                        _timerBadgeVisuals.Add(new TimerBadgeVisual(c, timeBadge));
                }
             break;
            case ComponentKind.CircuitBreaker:
            case ComponentKind.Fuse:
                AddLeftSideLabel(c, c.Tag, 13, 9);
                AddLine(group, 50, 2, 50, 62, stroke, 2);

                group.Children.Add(new Rectangle
                {
                    Width = 14,
                    Height = 36,
                    Stroke = stroke,
                    StrokeThickness = 2,
                    Fill = (_simulator.IsRunning && _simulator.GetState(c.Id) == "Сработал") 
                        ? Brush("#EF4444") 
                        : Brushes.Transparent
                });
                Canvas.SetLeft(group.Children[^1], 43);
                Canvas.SetTop(group.Children[^1], 14);

                AddTerminalNumber(group, "1", 37, 2, stroke);
                AddTerminalNumber(group, "2", 37, 52, stroke);

                AddRotatedLabel(c, c.Tag, 16, -5, 9);
                break;
            case ComponentKind.DifferentialBreaker:
                AddLine(group, 10, 28, 34, 28, stroke, 2);
                group.Children.Add(new Rectangle { Width = 32, Height = 38, Stroke = stroke, StrokeThickness = 1.8 });
                Canvas.SetLeft(group.Children[^1], 34); Canvas.SetTop(group.Children[^1], 9);
                AddLine(group, 40, 18, contactClosed ? 50 : 53, contactClosed ? 28 : 8, stroke, 2);
                if (c.Kind == ComponentKind.DifferentialBreaker)
                {
                    group.Children.Add(new TextBlock { Text = "Δ", FontSize = 15, Foreground = stroke, FontWeight = FontWeight.Bold });
                    Canvas.SetLeft(group.Children[^1], 42); Canvas.SetTop(group.Children[^1], 27);
                }
                AddLine(group, 66, 28, 90, 28, stroke, 2);
                break;
            case ComponentKind.AcSupply:
                AddLine(group, 10, 28, 33, 28, stroke, 2);
                group.Children.Add(new Ellipse { Width = 34, Height = 34, Stroke = stroke, StrokeThickness = 2 });
                Canvas.SetLeft(group.Children[^1], 33); Canvas.SetTop(group.Children[^1], 11);
                group.Children.Add(new TextBlock { Text = "~", FontSize = 22, Foreground = stroke });
                Canvas.SetLeft(group.Children[^1], 42); Canvas.SetTop(group.Children[^1], 13);
                AddLine(group, 67, 28, 90, 28, stroke, 2);
                var acInfo = new TextBlock { Text = $"{c.Phases}~ {c.Voltage}V", FontSize = 9, Foreground = stroke, TextAlignment = TextAlignment.Center, Width = 72 };
                Canvas.SetLeft(acInfo, 14); Canvas.SetTop(acInfo, 45); group.Children.Add(acInfo);
                break;
            case ComponentKind.Supply24V:
                AddLine(group, 10, 28, 40, 28, stroke, 2);
                AddLine(group, 40, 13, 40, 43, stroke, 3);
                AddLine(group, 52, 19, 52, 37, stroke, 2);
                AddLine(group, 52, 28, 90, 28, stroke, 2);
                group.Children.Add(new TextBlock { Text = "+", Foreground = stroke, FontSize = 10 });
                Canvas.SetLeft(group.Children[^1], 38); Canvas.SetTop(group.Children[^1], 1);
                group.Children.Add(new TextBlock { Text = "−", Foreground = stroke, FontSize = 10 });
                Canvas.SetLeft(group.Children[^1], 49); Canvas.SetTop(group.Children[^1], 38);
                break;
            case ComponentKind.Lamp:
            case ComponentKind.BlinkingLamp:
                var lampOn = !preview && _simulator.IsRunning && _simulator.IsEnergized(c.Id) &&
                    (c.Kind != ComponentKind.BlinkingLamp || _blinkOn);
                var sourceGlow = Color.Parse(string.IsNullOrWhiteSpace(c.GlowColorHex) ? "#FACC15" : c.GlowColorHex);
                var glowBrush = new SolidColorBrush(sourceGlow);
                var lampStroke = lampOn ? glowBrush : stroke;
                Ellipse? halo = null;
                if (lampOn || c.Kind == ComponentKind.BlinkingLamp)
                {
                    var haloColor = Color.FromArgb(95, sourceGlow.R, sourceGlow.G, sourceGlow.B);
                    halo = new Ellipse
                    {
                        Width = 54,
                        Height = 54,
                        Fill = new SolidColorBrush(haloColor),
                        Effect = new DropShadowEffect { Color = sourceGlow, BlurRadius = 20, OffsetX = 0, OffsetY = 0, Opacity = 0.55 },
                        IsVisible = lampOn,
                        IsHitTestVisible = false
                    };
                    group.Children.Add(halo);
                    Canvas.SetLeft(group.Children[^1], 23);
                    Canvas.SetTop(group.Children[^1], 5);
                }
                var bulb = new Ellipse { Width = 32, Height = 32, Stroke = lampStroke, Fill = lampOn ? glowBrush : Brushes.Transparent, StrokeThickness = 2 };
                group.Children.Add(bulb);
                Canvas.SetLeft(group.Children[^1], 34); Canvas.SetTop(group.Children[^1], 16);
                var lampLines = new[]
                {
                    AddLine(group, 39, 21, 61, 43, lampStroke, 2),
                    AddLine(group, 61, 21, 39, 43, lampStroke, 2),
                    AddLine(group, 50, 2, 50, 16, lampStroke, 2),
                    AddLine(group, 50, 48, 50, 62, lampStroke, 2)
                };
                Polyline? signalLine = null;
                if (c.Kind == ComponentKind.BlinkingLamp)
                {
                    signalLine = new Polyline
                    {
                        Points = new PointCollection
                        {
                            new(76, 22), new(76, 28), new(82, 28), new(82, 34), new(76, 34), new(76, 40)
                        },
                        Stroke = lampStroke,
                        StrokeThickness = 2,
                    };
                    group.Children.Add(signalLine);
                    if (!preview && halo is not null)
                        _blinkingLampVisuals.Add(new BlinkingLampVisual(c.Id, halo, bulb, lampLines, signalLine, stroke, glowBrush));
                }
                break;
            case ComponentKind.Motor:
            case ComponentKind.DcMotor:
            case ComponentKind.AcMotor:
            case ComponentKind.AcMotor1P:
            case ComponentKind.AcMotorStarDelta:
                var motorOn = !preview && _simulator.IsRunning && _simulator.IsEnergized(c.Id);
                var motorStroke = motorOn ? Brush(_darkTheme ? "#EF4444" : "#DC2626") : stroke;
                if (c.Kind is ComponentKind.Motor or ComponentKind.DcMotor)
                {
                    AddLine(group, 10, 28, 31, 28, motorStroke, 2);
                    AddLine(group, 69, 28, 90, 28, motorStroke, 2);
                }
                if (motorOn)
                {
                    group.Children.Add(new Ellipse
                 {
                     Width = 42, Height = 42, Fill = Brush("#FEE2E2"),
                     Stroke = Brush("#FCA5A5"), StrokeThickness = 1.4, Opacity = 0.35
                 });
                    Canvas.SetLeft(group.Children[^1], 29); Canvas.SetTop(group.Children[^1], 7);
                }
                if (c.Kind == ComponentKind.AcMotorStarDelta)
                {
                    // 3 верхних вывода (как у AcMotor)
                    AddLine(group, 30, 2, 37, 14, motorStroke, 2);
                    AddLine(group, 50, 2, 50, 9, motorStroke, 2);
                    AddLine(group, 70, 2, 63, 14, motorStroke, 2);

                    // 3 нижних вывода
                    AddLine(group, 30, 62, 37, 42, motorStroke, 2);
                    AddLine(group, 50, 62, 50, 47, motorStroke, 2);
                    AddLine(group, 70, 62, 63, 42, motorStroke, 2);

                    // Обозначения выводов
                    var pinLabels = new (string Text, double X, double Y)[]
                    {
                        ("U1", 19, 1), ("V1", 40, -1), ("W1", 72, 1),
                        ("W2", 19, 51), ("U2", 40, 53), ("V2", 72, 51)
                    };
                    foreach (var (text, lx, ly) in pinLabels)
                    {
                        var lbl = new TextBlock
                        {
                            Text = text,
                            Foreground = motorStroke,
                            FontSize = 7.5,
                            FontWeight = FontWeight.SemiBold,
                            Tag = "NoZoom"
                        };
                        Canvas.SetLeft(lbl, lx);
                        Canvas.SetTop(lbl, ly);
                        group.Children.Add(lbl);
                    }
                }
                else if (c.Kind == ComponentKind.AcMotor)
                {
                    AddLine(group, 30, 2, 37, 14, motorStroke, 2);
                    AddLine(group, 50, 2, 50, 9, motorStroke, 2);
                    AddLine(group, 70, 2, 63, 14, motorStroke, 2);
                }
                else if (c.Kind == ComponentKind.AcMotor1P)
                {
                    AddLine(group, 30, 2, 37, 14, motorStroke, 2);
                    AddLine(group, 70, 2, 63, 14, motorStroke, 2);
                }
                group.Children.Add(new Ellipse { Width = 38, Height = 38, Stroke = motorStroke, StrokeThickness = 2 });
                Canvas.SetLeft(group.Children[^1], 31); Canvas.SetTop(group.Children[^1], 9);
                group.Children.Add(new TextBlock
                    {
                        Text = "M",
                        Foreground = motorStroke,
                        FontSize = 16,
                        FontWeight = FontWeight.SemiBold,
                        Tag = "NoZoom"
                    });
                Canvas.SetLeft(group.Children[^1], 42); Canvas.SetTop(group.Children[^1], 13);
                group.Children.Add(new TextBlock { Text = c.Kind is ComponentKind.AcMotor or ComponentKind.AcMotorStarDelta ? "3~" : c.Kind == ComponentKind.AcMotor1P ? "1~" : "—", Foreground = motorStroke, FontSize = 10, FontWeight = FontWeight.Bold, Tag = "NoZoom" });
                Canvas.SetLeft(group.Children[^1], 44); Canvas.SetTop(group.Children[^1], 32);

                if (motorOn && c.Kind == ComponentKind.AcMotorStarDelta)
                {
                    var mode = _simulator.GetMotorConnectionMode(c.Id);
                    if (mode != CircuitSimulator.MotorConnectionMode.None)
                    {
                        var indicatorBrush = Brush("#F59E0B");
                        var glow = new Ellipse
                        {
                            Width = 18,
                            Height = 18,
                            Fill = Brush("#40FACC15"),
                            Stroke = indicatorBrush,
                            StrokeThickness = 1.2,
                            IsHitTestVisible = false
                        };
                        Canvas.SetLeft(glow, 73);
                        Canvas.SetTop(glow, 19);
                        group.Children.Add(glow);

                        if (mode == CircuitSimulator.MotorConnectionMode.Star)
                        {
                            AddLine(group, 77, 23, 82, 28, indicatorBrush, 1.8);
                            AddLine(group, 87, 23, 82, 28, indicatorBrush, 1.8);
                            AddLine(group, 82, 28, 82, 34, indicatorBrush, 1.8);
                        }
                        else
                        {
                            group.Children.Add(new Polygon
                            {
                                Points = new PointCollection { new(82, 22.5), new(87.5, 33), new(76.5, 33) },
                                Stroke = indicatorBrush,
                                StrokeThickness = 1.8,
                                Fill = Brushes.Transparent,
                                StrokeJoin = PenLineJoin.Round,
                                IsHitTestVisible = false
                            });
                        }
                    }
                }

                if (motorOn)
                {
                    var clockwise = c.Kind is ComponentKind.AcMotor or ComponentKind.AcMotorStarDelta
                        ? _simulator.IsMotorClockwise(c.Id)
                        : c.Rotation % 180 == 0;
                    var startX = clockwise ? 39.0 : 61.0;
                    var tipX = clockwise ? 61.0 : 39.0;
                    var arc = Geometry.Parse(FormattableString.Invariant($"M {startX},62 Q 50,44 {tipX},62"));
                    group.Children.Add(new Avalonia.Controls.Shapes.Path { Data = arc, Stroke = motorStroke, StrokeThickness = 2.2, Fill = Brushes.Transparent });
                    var tdx = tipX - 50.0;
                    var tdy = 62.0 - 44.0;
                    var tangentLength = Math.Sqrt(tdx * tdx + tdy * tdy);
                    tdx /= tangentLength;
                    tdy /= tangentLength;
                    var pdx = -tdy;
                    var pdy = tdx;
                    var headBaseX = tipX - tdx * 5;
                    var headBaseY = 62.0 - tdy * 5;
                    AddLine(group, tipX, 62, headBaseX + pdx * 3, headBaseY + pdy * 3, motorStroke, 2.2);
                    AddLine(group, tipX, 62, headBaseX - pdx * 3, headBaseY - pdy * 3, motorStroke, 2.2);
                }
                break;
        }

        if (c.Kind == ComponentKind.ThermalRelay && !preview && _simulator.IsRunning && _simulator.IsThermalRelayTripped(c.Id))
        {
            group.Children.Add(new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = Brush("#EF4444"),
                Stroke = Brush("#B91C1C"),
                StrokeThickness = 0.8,
                IsHitTestVisible = false
            });
            Canvas.SetLeft(group.Children[^1], 89);
            Canvas.SetTop(group.Children[^1], 20);
        }

        SetSymbolStrokeThickness(group, 1.4);

        var symbolScaleX = c.Kind switch
        {
            ComponentKind.ThermalRelay or ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P
                or ComponentKind.Rcd1PN or ComponentKind.Rcd3PN
                or ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN
                or ComponentKind.Breaker2P or ComponentKind.Breaker3P or ComponentKind.Breaker3PN => 1.0,
            ComponentKind.SurgeProtector1P or ComponentKind.SurgeProtector3PN => ComponentTerminals.PoleSpacing / 50.0,
            _ => 1.0
        };
        var renderAngle = c.Kind == ComponentKind.DrawLine
            ? (c.LinePoints is { Count: >= 2 } ? 0 : (c.LineAngle ?? c.Rotation))
            : c.Rotation;
        var symbolTransform = new TransformGroup();
        if (symbolScaleX != 1.0) symbolTransform.Children.Add(ScaleAbout(symbolScaleX, 1, 50, 32));
        symbolTransform.Children.Add(RotateAbout(renderAngle, 50, 32));
        group.RenderTransform = symbolTransform;
        group.RenderTransformOrigin = RelativePoint.TopLeft;
        Canvas.SetLeft(group, c.X - 50); Canvas.SetTop(group, c.Y - 32); ActiveCanvas.Children.Add(group);
        if (c.Kind == ComponentKind.DrawLine && !preview && !_simulator.IsRunning && _selectedComponentIds.Contains(c.Id))
        {
            foreach (var pt in GetPolylineWorldPoints(c))
                DrawSelectionHandle(pt);
        }
        if (c.Kind is ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN or ComponentKind.Breaker2P or ComponentKind.Breaker3P or ComponentKind.Breaker3PN or ComponentKind.Rcd1PN or ComponentKind.Rcd3PN or ComponentKind.ThermalRelay or ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P)
        {
            var poleCount = c.Kind switch
            {
                ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar => 1,
                ComponentKind.Breaker1PN or ComponentKind.Breaker2P => 2,
                ComponentKind.Rcd1PN => 2,
                ComponentKind.Rcd3PN => 4,
                ComponentKind.ThermalRelay => 3,
                ComponentKind.Contactor2P => 2,
                ComponentKind.Contactor3P => 3,
                ComponentKind.Contactor4P => 4,
                ComponentKind.Breaker3P => 3,
                _ => 4
            };
            var poleSpacing = ComponentTerminals.PoleSpacing;
            var leftDist = c.Kind switch
            {
                ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar => 34.0,
                ComponentKind.Breaker1PN or ComponentKind.Breaker2P => 44.0,
                ComponentKind.Breaker3P => 54.0,
                ComponentKind.Breaker3PN => 64.0,
                ComponentKind.Rcd1PN => 52.0,
                ComponentKind.Rcd3PN => 72.0,
                ComponentKind.ThermalRelay => 48.0,
                _ => poleSpacing * (poleCount - 1) / 2.0 + 16.0
            };
            var labelText = string.IsNullOrWhiteSpace(c.Tag)
                ? c.Tag
                : c.Tag.StartsWith('-') ? c.Tag : $"-{c.Tag}";
            AddLeftSideLabel(c, labelText, leftDist, 9);

            // У Unifilar цифры клемм не рисуются (как на образце)
            if (c.Kind != ComponentKind.BreakerUnifilar)
            {
                for (var pole = 0; pole < poleCount; pole++)
                {
                    var isContactor = c.Kind is ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P;
                    var inTermId = isContactor ? $"P{pole + 1}in" : pole == 0 ? "Lin" : pole == 1 ? "Nin" : $"L{pole + 1}in";
                    var outTermId = isContactor ? $"P{pole + 1}out" : pole == 0 ? "Lout" : pole == 1 ? "Nout" : $"L{pole + 1}out";

                    if (c.Kind == ComponentKind.Breaker1P)
                    {
                        inTermId = "L";
                        outTermId = "R";
                    }

                    var pIn = TerminalPosition(c, inTermId);
                    var pOut = TerminalPosition(c, outTermId);

                    var isHorizontal = c.Rotation % 180 != 0;
                    var isNeutralPole = (c.Kind == ComponentKind.Breaker1PN && pole == 1) ||
                                        (c.Kind == ComponentKind.Breaker3PN && pole == 3);
                    var topNum = isNeutralPole ? "N" : (pole * 2 + 1).ToString();
                    var botNum = isNeutralPole ? "N" : (pole * 2 + 2).ToString();

                    AddUprightTerminalNumber(topNum, pIn, isHorizontal && pIn.X < c.X);
                    AddUprightTerminalNumber(botNum, pOut, isHorizontal && pOut.X < c.X);
                }
            }
        }
        
        if (c.Kind is ComponentKind.ThermalRelayAuxNO_NC)
            AddLeftSideLabel(c, $"-{c.Tag}", 50, 9);
        else if (c.Kind is ComponentKind.OverloadNO or ComponentKind.ThermalRelayAuxNC)
            AddLeftSideLabel(c, $"-{c.Tag}", 32, 9);
        else if (c.Kind is ComponentKind.AuxContactNO_NC or ComponentKind.ToggleSwitchNO_NC or ComponentKind.TimerOnOffContactNO_NC)
            AddLeftSideLabel(c, c.Tag, 38, 9);
        else if (c.Kind is ComponentKind.TimerOnContactNO or ComponentKind.TimerOnContactNC)
            AddLeftSideLabel(c, c.Tag, 30, 9);
        else if (c.Kind is ComponentKind.PushButtonNO or ComponentKind.PushButtonNC or ComponentKind.PushButtonNO_NC or ComponentKind.PushButtonCon
            or ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC
            or ComponentKind.LimitSwitchNO or ComponentKind.LimitSwitchNC or ComponentKind.CrossoverSwitch)
            AddLeftSideLabel(c, c.Tag, 42, 9);
        else if (c.Kind is ComponentKind.ToggleSwitchCon
            or ComponentKind.AuxContactNO or ComponentKind.AuxContactNC or ComponentKind.ConContact or ComponentKind.OverloadNC
            or ComponentKind.TimerOffContactNO or ComponentKind.TimerOffContactNC)
            AddLeftSideLabel(c, c.Tag, 18, 9);
        else if (c.Kind is ComponentKind.Lamp or ComponentKind.BlinkingLamp or ComponentKind.Bell or ComponentKind.Siren)
            AddLeftSideLabel(c, c.Tag, 22, 11);
        else if (c.Kind is ComponentKind.DcMotor or ComponentKind.AcMotor or ComponentKind.AcMotor1P or ComponentKind.AcMotorStarDelta)
            AddLeftSideLabel(c, c.Tag, 25, 9);
        else if (c.Kind == ComponentKind.Coil)
            AddLeftSideLabel(c, c.Tag, 22, 9);
        else if (c.Kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay)
            AddLeftSideLabel(c, c.Tag, 32, 9);
        else if (c.Kind is ComponentKind.PushButtonNO_NC or ComponentKind.LimitSwitchNO or ComponentKind.LimitSwitchNC)
            AddLeftSideLabel(c, c.Tag, 56, 9);
        else if (c.Kind is ComponentKind.PushButtonNO or ComponentKind.PushButtonNC or ComponentKind.PushButtonCon)
            AddLeftSideLabel(c, c.Tag, 44, 9);
        else if (c.Kind == ComponentKind.CrossoverSwitch)
            AddLeftSideLabel(c, c.Tag, 48, 9);
        // Ручки для прямоугольника: 4 угла
        if (c.Kind == ComponentKind.DrawRectangle && !preview && !_simulator.IsRunning && _selectedComponentIds.Contains(c.Id))
        {
            var bw = c.CustomWidth > 0 ? c.CustomWidth : 80;
            var bh = c.CustomHeight > 0 ? c.CustomHeight : 50;
            var corners = new[]
            {
                new Point(c.X - bw / 2.0, c.Y - bh / 2.0),
                new Point(c.X + bw / 2.0, c.Y - bh / 2.0),
                new Point(c.X + bw / 2.0, c.Y + bh / 2.0),
                new Point(c.X - bw / 2.0, c.Y + bh / 2.0)
            };
            var angles = new[] { -135.0, -45.0, 45.0, 135.0 };
            for (var i = 0; i < 4; i++)
                DrawResizeHandle(corners[i], angles[i]);
        }

        // Ручки для круга / эллипса: рамка, 4 угла (пропорционально) и треугольник площади
        if (c.Kind == ComponentKind.DrawEllipse && !preview && !_simulator.IsRunning && _selectedComponentIds.Contains(c.Id))
        {
            var ew = c.CustomWidth > 0 ? c.CustomWidth : 70;
            var eh = c.CustomHeight > 0 ? c.CustomHeight : 50;

            var frame = new Rectangle
            {
                Width = ew,
                Height = eh,
                Stroke = Brush("#60A5FA"),
                StrokeThickness = 1.0,
                StrokeDashArray = new DoubleCollection { 3, 2 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(frame, c.X - ew / 2.0);
            Canvas.SetTop(frame, c.Y - eh / 2.0);
            canvas.Children.Add(frame);

            var corners = new[]
            {
                new Point(c.X - ew / 2.0, c.Y - eh / 2.0),
                new Point(c.X + ew / 2.0, c.Y - eh / 2.0),
                new Point(c.X + ew / 2.0, c.Y + eh / 2.0),
                new Point(c.X - ew / 2.0, c.Y + eh / 2.0)
            };
            foreach (var pt in corners)
                DrawSelectionHandle(pt);

            DrawResizeHandle(new Point(c.X, c.Y + eh / 2.0 + 12), -90);
        }

        // Текст: один маркер для увеличения/уменьшения шрифта
        if (c.Kind == ComponentKind.TextLabel && !preview && !_simulator.IsRunning && _selectedComponentIds.Contains(c.Id))
            DrawResizeHandle(GetTextResizeHandle(c), 45);

        foreach (var terminal in ComponentTerminals.Get(c))
        {
            var p = TerminalPosition(c, terminal.Id);
            DrawTerminal(p.X, p.Y);
            if (c.Kind == ComponentKind.AcSupply && c.Phases == 3)
            {
                var termLabel = new TextBlock { Text = terminal.Label, FontSize = FontSizeForZoom(8), Foreground = _darkTheme ? Brushes.White : Brush("#475569"), IsHitTestVisible = false };
                Canvas.SetLeft(termLabel, p.X < c.X ? p.X - 16 : p.X + 4); Canvas.SetTop(termLabel, p.Y - 14); canvas.Children.Add(termLabel);
            }
        }
    }

    private void AddCanvasLabel(string text, double x, double y, double fontSize, Canvas? target = null)
    {
        var label = new TextBlock { Text = text, FontSize = FontSizeForZoom(fontSize), Foreground = _darkTheme ? Brushes.White : Brushes.Black, IsHitTestVisible = false };
        Canvas.SetLeft(label, x); Canvas.SetTop(label, y); (target ?? ActiveCanvas).Children.Add(label);
    }

    private void AddLeftSideLabel(ComponentModel c, string text, double leftEdgeDistance, double fontSize, Canvas? target = null)
    {
        if (string.IsNullOrEmpty(text)) return;

        const double boxW = 72.0;
        const double halfH = 6.5;
        var angle = ((c.Rotation % 360) + 360) % 360;

        var label = new TextBlock
        {
            Text = text,
            FontSize = FontSizeForZoom(fontSize),
            Foreground = _darkTheme ? Brushes.White : Brushes.Black,
            Width = boxW,
            IsHitTestVisible = false
        };

        switch (angle)
        {
            case 90:
                label.TextAlignment = TextAlignment.Center;
                Canvas.SetLeft(label, c.X - boxW / 2.0);
                Canvas.SetTop(label, c.Y + leftEdgeDistance);
                break;
            case 180:
                label.TextAlignment = TextAlignment.Left;
                Canvas.SetLeft(label, c.X + leftEdgeDistance);
                Canvas.SetTop(label, c.Y - halfH);
                break;
            case 270:
                label.TextAlignment = TextAlignment.Center;
                Canvas.SetLeft(label, c.X - boxW / 2.0);
                Canvas.SetTop(label, c.Y - leftEdgeDistance - halfH * 2);
                break;
            default:
                label.TextAlignment = TextAlignment.Right;
                Canvas.SetLeft(label, c.X - leftEdgeDistance - boxW);
                Canvas.SetTop(label, c.Y - halfH);
                break;
        }

        (target ?? ActiveCanvas).Children.Add(label);
    }

    private void AddRotatedLabel(ComponentModel c, string text, double localOffsetX, double localOffsetY, double fontSize, Canvas? target = null)
    {
        if (string.IsNullOrEmpty(text)) return;

        // Примерный полуразмер текста, чтобы вращать вокруг центра самой надписи
        var halfW = Math.Max(4.0, text.Length * fontSize * 0.3);
        const double halfH = 6.0;

        var cx = localOffsetX + halfW;
        var cy = localOffsetY + halfH;

        var rad = ((c.Rotation % 360) + 360) % 360 * Math.PI / 180.0;
        var rx = cx * Math.Cos(rad) - cy * Math.Sin(rad);
        var ry = cx * Math.Sin(rad) + cy * Math.Cos(rad);

        AddCanvasLabel(text, c.X + rx - halfW, c.Y + ry - halfH, fontSize, target);
    }

    

private double FontSizeForZoom(double baseSize)
{
    return baseSize;
}

private void ApplyZoomToSchematicText(Panel panel)
{
    foreach (var child in panel.Children)
    {
        if (child is TextBlock text)
        {
            if (text.Tag?.ToString() == "NoZoom")
                continue;

            if (text.DataContext is not double baseFontSize)
            {
                baseFontSize = text.FontSize;
                text.DataContext = baseFontSize;
            }

            var zoomFactor = Math.Clamp(Math.Pow(_zoom, -0.25), 0.78, 1.32);
            text.FontSize = baseFontSize * zoomFactor;
        }
        else if (child is Panel nestedPanel)
        {
            ApplyZoomToSchematicText(nestedPanel);
        }
    }
}


    private void DrawPowerMarker(Canvas group, ComponentKind kind, IBrush stroke, int rotation)
    {
        var labels = ComponentTerminals.GetPowerConductorLabels(kind, rotation);
        if (labels.Count == 0) return;

        var step = labels.Count switch
        {
            1 => 0.0,
            _ => ComponentTerminals.PoleSpacing
        };
        var firstY = 32.0 - step * (labels.Count - 1) / 2.0;
        const double labelRightShift = 7;
        var rotationRadians = rotation * Math.PI / 180.0;
        var labelShiftX = labelRightShift * Math.Cos(rotationRadians);
        var labelShiftY = -labelRightShift * Math.Sin(rotationRadians);

        for (var i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            var y = firstY + i * step;

            var labelText = new TextBlock
            {
                Text = kind == ComponentKind.PowerDcEarth && label == "PE" ? "" : label,
                Foreground = stroke,
                FontSize = FontSizeForZoom(label.Length > 2 ? 9 : 10),
                FontWeight = FontWeight.SemiBold,
                Width = 22,
                TextAlignment = TextAlignment.Left
            };
            if (rotation != 0)
            {
                labelText.RenderTransform = new RotateTransform(-rotation);
                labelText.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            }
            Canvas.SetLeft(labelText, 2 + labelShiftX);
            Canvas.SetTop(labelText, y - 7 + labelShiftY);
            group.Children.Add(labelText);

            if (label == "PE")
            {
                // Protective-earth symbol: short vertical stem and three decreasing bars.
                AddLine(group, 27, y - 5, 27, y - 1, stroke, 1.5);
                AddLine(group, 21, y - 1, 33, y - 1, stroke, 1.5);
                AddLine(group, 23, y + 2, 31, y + 2, stroke, 1.5);
                AddLine(group, 25, y + 5, 29, y + 5, stroke, 1.5);
                AddLine(group, 36, y, 90, y, stroke, 2.0);
            }
            else
            {
                AddLine(group, 27, y, 90, y, stroke, 2.0);
            }
        }
    }

    private void DrawMultiPoleDevice(Canvas group, ComponentKind kind, IBrush stroke, bool closed, string tag,
        IReadOnlySet<int>? conductingPoles = null)
    {
        
        if (kind is ComponentKind.Contactor2P or ComponentKind.Contactor3P or ComponentKind.Contactor4P)
        {
            var poles = kind == ComponentKind.Contactor2P ? 2 : kind == ComponentKind.Contactor3P ? 3 : 4;
            var contactorSpacing = ComponentTerminals.PoleSpacing;
            var contactorFirstX = 50 - contactorSpacing * (poles - 1) / 2;

            // Mechanical link and main poles share the same open-contact shape
            // for all pole counts; the coil with the matching tag closes them.
            var bladeMidOffset = closed ? 3.0 : -4.0;
            var firstBladeMidX = contactorFirstX + bladeMidOffset;
            var lastBladeMidX = contactorFirstX + contactorSpacing * (poles - 1) + bladeMidOffset;
            group.Children.Add(new Line
            {
                StartPoint = new Point(firstBladeMidX, 32),
                EndPoint = new Point(lastBladeMidX, 32),
                Stroke = stroke,
                StrokeThickness = 1.3,
                StrokeDashArray = new DoubleCollection { 3.5, 2.5 },
                IsHitTestVisible = false
            });

            for (var pole = 0; pole < poles; pole++)
            {
                var x = contactorFirstX + contactorSpacing * pole;
                var contactStroke = conductingPoles?.Contains(pole) == true
                 ? Brush(_darkTheme ? "#EF4444" : "#DC2626")
                 : stroke;
                AddLine(group, x, 2, x, 20, contactStroke, 1.5);
                DrawSwitchBlade(group, x, 20, 44, contactStroke, closed, 8, 1.5);
                AddLine(group, x, 44, x, 62, contactStroke, 1.5);
                
            }
            return;
        }

        if (kind == ComponentKind.ThermalRelay)
        {
            // Three-pole thermal relay with a shared rectangular housing and
            // one thermal element per phase, matching the supplied reference.
            var poleSpacing = ComponentTerminals.PoleSpacing;
            var firstPoleX = 50 - poleSpacing;
            const double housingTop = 18;
            const double housingBottom = 46;
            const double housingLeft = 19;
            const double housingWidth = 67;

            AddLine(group, 6, 32, housingLeft, 32, stroke, 1.4);

            group.Children.Add(new Rectangle
            {
                Width = housingWidth,
                Height = housingBottom - housingTop,
                Stroke = stroke,
                StrokeThickness = 1.4,
                Fill = Brushes.Transparent
            });
            Canvas.SetLeft(group.Children[^1], housingLeft);
            Canvas.SetTop(group.Children[^1], housingTop);

            // Three adjacent chambers represent the relay's phase elements.
           

            for (var pole = 0; pole < 3; pole++)
            {
                var x = firstPoleX + poleSpacing * pole;
                // The phase conductor follows the stepped thermal element
                // inside the housing: down, right, down, left, and down.
                group.Children.Add(new Polyline
                {
                    Points = new PointCollection
                    {
                        new(x, 0), new(x, 25), new(x + 9, 25),
                        new(x + 9, 39),
                        new(x, 39), new(x, 64)
                    },
                    Stroke = stroke,
                    StrokeThickness = 1.4,
                });
            }
            return;
        }

        if (kind == ComponentKind.Rcd3PN)
        {
            var rcdPoleSpacing = ComponentTerminals.PoleSpacing; // 20 px
            const int poleCount = 4;
            var rcdFirstX = 50 - rcdPoleSpacing * (poleCount - 1) / 2; // 20, 40, 60, 80

            // Сдвинули квадрат влево (-30 вместо -24)
            var rcdDetectorX = rcdFirstX - 30;
            AddLine(group, rcdDetectorX - 5, 2, rcdDetectorX - 5, 29, stroke, 1.5);
            AddLine(group, rcdDetectorX - 5, 16, rcdDetectorX, 16, stroke, 1.2);
            group.Children.Add(new Rectangle { Width = 14, Height = 14, Stroke = stroke, StrokeThickness = 1.2 });
            Canvas.SetLeft(group.Children[^1], rcdDetectorX); Canvas.SetTop(group.Children[^1], 9);
            AddLine(group, rcdDetectorX + 7, 9, rcdDetectorX + 7, 23, stroke, 1.0);
            AddLine(group, rcdDetectorX, 16, rcdDetectorX + 14, 16, stroke, 1.0);
            AddLine(group, rcdDetectorX + 14, 16, rcdFirstX, 16, stroke, 1.2);
            AddLine(group, rcdDetectorX + 7, 23, rcdDetectorX + 7, 28, stroke, 1.2);
            AddLine(group, rcdDetectorX + 7, 28, rcdDetectorX + 12, 28, stroke, 1.2);

            for (var pole = 0; pole < poleCount; pole++)
            {
                var x = rcdFirstX + rcdPoleSpacing * pole;
                AddLine(group, x, 2, x, 19, stroke, 1.5);
                if (closed)
                    DrawSwitchBlade(group, x, 19, 48, stroke, true, 8, 1.5);
                else
                    AddLine(group, x - 8, 25, x, 48, stroke, 1.5); // укороченная косая линия
                AddLine(group, x, 48, x, 62, stroke, 1.5);
            }

            group.Children.Add(new Ellipse
            {
                Width = rcdPoleSpacing * (poleCount - 1) + 12,
                Height = 12,
                Stroke = stroke,
                StrokeThickness = 1.1,
                Fill = Brushes.Transparent
            });
            Canvas.SetLeft(group.Children[^1], rcdFirstX - 6);
            Canvas.SetTop(group.Children[^1], 42);

            // Буква L строго по центру квадрата
            group.Children.Add(new TextBlock { Text = "L", Foreground = stroke, FontSize = 9, Width = 14, TextAlignment = TextAlignment.Center });
            Canvas.SetLeft(group.Children[^1], rcdDetectorX);
            Canvas.SetTop(group.Children[^1], 40);
            return;
        }

        if (kind == ComponentKind.Rcd1PN)
        {
            AddLine(group, 4, 2, 4, 29, stroke, 1.5);
            AddLine(group, 4, 16, 9, 16, stroke, 1.2);
            group.Children.Add(new Rectangle { Width = 14, Height = 14, Stroke = stroke, StrokeThickness = 1.2 });
            Canvas.SetLeft(group.Children[^1], 9); Canvas.SetTop(group.Children[^1], 9);
            AddLine(group, 16, 9, 16, 23, stroke, 1.0);
            AddLine(group, 9, 16, 23, 16, stroke, 1.0);
            AddLine(group, 23, 16, 40, 16, stroke, 1.2);
            AddLine(group, 16, 23, 16, 28, stroke, 1.2);
            AddLine(group, 16, 28, 22, 28, stroke, 1.2);

            foreach (var x in new[] { 40.0, 60.0 })
            {
                AddLine(group, x, 2, x, 19, stroke, 1.5);
                if (closed)
                    DrawSwitchBlade(group, x, 19, 48, stroke, true, 8, 1.5);
                else
                    AddLine(group, x - 8, 25, x, 48, stroke, 1.5); // укороченная косая линия
                AddLine(group, x, 48, x, 62, stroke, 1.5);
            }

            group.Children.Add(new Ellipse { Width = 32, Height = 12, Stroke = stroke, StrokeThickness = 1.1, Fill = Brushes.Transparent });
            Canvas.SetLeft(group.Children[^1], 34); Canvas.SetTop(group.Children[^1], 42);

            // Буква L строго по центру квадрата (Left = 9, Width = 14)
            group.Children.Add(new TextBlock { Text = "L", Foreground = stroke, FontSize = 9, Width = 14, TextAlignment = TextAlignment.Center });
            Canvas.SetLeft(group.Children[^1], 9);
            Canvas.SetTop(group.Children[^1], 40);
            return;
        }
        if (kind is ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.Breaker1PN
            or ComponentKind.Breaker2P or ComponentKind.Breaker3P or ComponentKind.Breaker3PN)
        {
            var poleCount = kind switch
            {
                ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar => 1,
                ComponentKind.Breaker1PN or ComponentKind.Breaker2P => 2,
                ComponentKind.Breaker3P => 3,
                _ => 4
            };
            var poleSpacing = ComponentTerminals.PoleSpacing; // 20 px
            var breakerFirstX = 50.0 - poleSpacing * (poleCount - 1) / 2.0;
            var breakerLastX = breakerFirstX + poleSpacing * (poleCount - 1);

            // Привод слева: |---[+] и пунктир по ножам и в камеры
            var handleX = breakerFirstX - 28.0;
            var boxLeft = breakerFirstX - 24.0;
            var boxMidX = boxLeft + 3.5;

            AddLine(group, handleX, 16, handleX, 23, stroke, 1.4);
            group.Children.Add(new Line
            {
                StartPoint = new Point(handleX, 19.5),
                EndPoint = new Point(boxLeft, 19.5),
                Stroke = stroke, StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 2.0, 1.8 }
            });
            group.Children.Add(new Rectangle
            {
                Width = 7, Height = 7,
                Stroke = stroke, StrokeThickness = 1.3,
                Fill = Brushes.Transparent
            });
            Canvas.SetLeft(group.Children[^1], boxLeft);
            Canvas.SetTop(group.Children[^1], 16);
            AddLine(group, boxLeft, 19.5, boxLeft + 7, 19.5, stroke, 1.1);
            AddLine(group, boxMidX, 16, boxMidX, 23, stroke, 1.1);

            // Горизонтальный пунктир от [+] до крайнего правого ножа
            var lastBladeMidX = breakerLastX - (closed ? 1.0 : 3.5);
            group.Children.Add(new Line
            {
                StartPoint = new Point(boxLeft + 7, 19.5),
                EndPoint = new Point(lastBladeMidX, 19.5),
                Stroke = stroke, StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 3.0, 2.0 }
            });

            // Вертикальный пунктир вниз + два отвода в тепловую и магнитную камеры
            group.Children.Add(new Line
            {
                StartPoint = new Point(boxMidX, 23),
                EndPoint = new Point(boxMidX, 50),
                Stroke = stroke, StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 3.0, 2.0 }
            });
            group.Children.Add(new Line
            {
                StartPoint = new Point(boxMidX, 38),
                EndPoint = new Point(breakerFirstX - 10, 38),
                Stroke = stroke, StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 2.5, 1.8 }
            });
            group.Children.Add(new Line
            {
                StartPoint = new Point(boxMidX, 50),
                EndPoint = new Point(breakerFirstX - 10, 50),
                Stroke = stroke, StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 2.5, 1.8 }
            });

            for (var i = 0; i < poleCount; i++)
            {
                var x = breakerFirstX + i * poleSpacing;
                var isNeutral = i == poleCount - 1 && kind is ComponentKind.Breaker1PN or ComponentKind.Breaker3PN;

                // Верхний вывод + кружок контакта
                AddLine(group, x, 2, x, 11, stroke, 1.5);
                group.Children.Add(new Ellipse
                {
                    Width = 4.4, Height = 4.4,
                    Stroke = stroke, StrokeThickness = 1.4,
                    Fill = Brushes.Transparent
                });
                Canvas.SetLeft(group.Children[^1], x - 2.2);
                Canvas.SetTop(group.Children[^1], 11);

                // Подвижный нож
                if (closed)
                    AddLine(group, x - 2.2, 12.5, x, 28, stroke, 1.5);
                else
                    AddLine(group, x - 7.0, 11.5, x, 28, stroke, 1.5);

                if (isNeutral)
                {
                    AddLine(group, x, 28, x, 62, stroke, 1.5);
                }
                else
                {
                    AddLine(group, x, 28, x, 32, stroke, 1.5);

                    // Верхняя камера: тепловой расцепитель
                    group.Children.Add(new Rectangle
                    {
                        Width = poleSpacing, Height = 12,
                        Stroke = stroke, StrokeThickness = 1.3,
                        Fill = Brushes.Transparent
                    });
                    Canvas.SetLeft(group.Children[^1], x - poleSpacing / 2.0);
                    Canvas.SetTop(group.Children[^1], 32);

                    group.Children.Add(new Polyline
                    {
                        Points = new PointCollection
                        {
                            new(x, 32), new(x, 35), new(x - 5, 35),
                            new(x - 5, 41), new(x, 41), new(x, 44)
                        },
                        Stroke = stroke, StrokeThickness = 1.4
                    });

                    // Нижняя камера: магнитный расцепитель I>
                    group.Children.Add(new Rectangle
                    {
                        Width = poleSpacing, Height = 12,
                        Stroke = stroke, StrokeThickness = 1.3,
                        Fill = Brushes.Transparent
                    });
                    Canvas.SetLeft(group.Children[^1], x - poleSpacing / 2.0);
                    Canvas.SetTop(group.Children[^1], 44);

                    AddLine(group, x - 4, 47, x - 4, 53, stroke, 1.3);
                    group.Children.Add(new Polyline
                    {
                        Points = new PointCollection { new(x - 1, 47.5), new(x + 5, 50), new(x - 1, 52.5) },
                        Stroke = stroke, StrokeThickness = 1.3
                    });

                    AddLine(group, x, 56, x, 62, stroke, 1.5);
                }
            }
            return;
        }
        
        var count = kind switch
        {
            ComponentKind.Breaker1P or ComponentKind.SurgeProtector1P => 1,
            ComponentKind.Breaker1PN or ComponentKind.Breaker2P or ComponentKind.Rcd1PN => 2,
            ComponentKind.Breaker3P => 3,
            _ => 4
        };
        var spacing = 50.0;
        var firstX = 50 - spacing * (count - 1) / 2;
        var isRcd = kind is ComponentKind.Rcd1PN or ComponentKind.Rcd3PN;
        var isThermal = kind == ComponentKind.ThermalRelay;
        var isSurge = kind is ComponentKind.SurgeProtector1P or ComponentKind.SurgeProtector3PN;
        var isMultiBreaker = kind is ComponentKind.Breaker1PN or ComponentKind.Breaker2P or ComponentKind.Breaker3P or ComponentKind.Breaker3PN;
        if (isRcd || isSurge)
        {
            group.Children.Add(new Rectangle { Width = count * spacing - 4, Height = 52, Stroke = stroke, StrokeThickness = 1.4 });
            Canvas.SetLeft(group.Children[^1], firstX - 10); Canvas.SetTop(group.Children[^1], 6);
            if (isRcd)
            {
                var detectorX = firstX - 31;
                group.Children.Add(new Rectangle { Width = 12, Height = 12, Stroke = stroke, StrokeThickness = 1.3 });
                Canvas.SetLeft(group.Children[^1], detectorX); Canvas.SetTop(group.Children[^1], 26);
                AddLine(group, detectorX + 3, 26, detectorX + 3, 38, stroke, 1);
                AddLine(group, detectorX + 8, 26, detectorX + 8, 38, stroke, 1);
                AddLine(group, detectorX, 32, detectorX + 12, 32, stroke, 1);
                group.Children.Add(new Line { StartPoint = new Point(detectorX + 12, 32), EndPoint = new Point(firstX - 10, 32), Stroke = stroke, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 } });
                group.Children.Add(new TextBlock { Text = "R", Foreground = stroke, FontSize = 8 });
                Canvas.SetLeft(group.Children[^1], detectorX + 3); Canvas.SetTop(group.Children[^1], 39);
            }
        }
        for (var i = 0; i < count; i++)
        {
            
            var x = firstX + i * spacing;
            AddLine(group, x, 0, x, 17, stroke, 1.7);
            if (isSurge)
            {
                AddLine(group, x - 5, 25, x + 5, 37, stroke, 1.5);
                AddLine(group, x + 5, 25, x - 5, 37, stroke, 1.5);
            }
            else if (isThermal)
            {
                // Each thermal pole is one continuous stepped conductor: down,
                // right, down, left, then down to the lower terminal.
                group.Children.Add(new Polyline
                {
                    Points = new PointCollection { new(x, 0), new(x, 25), new(x + 10, 25), new(x + 10, 39), new(x, 39), new(x, 64) },
                    Stroke = stroke,
                    StrokeThickness = 1.7
                });
            }
            else
            {
                DrawSwitchBlade(group, x, 17, 50, stroke, closed, 15, 1.7);
                var neutralPole = i == count - 1 && kind is ComponentKind.Breaker1PN or ComponentKind.Breaker3PN;
                if (isMultiBreaker && !neutralPole)
                {
                    DrawBreakerReleaseGlyph(group, x, closed, 15, stroke);
                }
            }
            if (!isThermal) AddLine(group, x, 50, x, 64, stroke, 1.7);
        }
    }


    private void ComponentSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (ClearSearchButton is not null)
            ClearSearchButton.IsVisible = !string.IsNullOrEmpty(ComponentSearchBox?.Text);
        RebuildComponentLibrary();
    }
    private void ClearSearch_Click(object? sender, RoutedEventArgs e)
    {
        if (ComponentSearchBox is not null)
        {
            ComponentSearchBox.Text = string.Empty;
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        }
    }

    private void BuildPalette()
    {
        _palette.Clear();

        // 1. Электропитание -> Однофазное
        AddPalette("Фаза", ComponentKind.PowerPhase, "X1");
        AddPalette("Нейтраль", ComponentKind.PowerNeutral, "X1");
        AddPalette("Земля", ComponentKind.PowerEarth, "X1");
        AddPalette("Фаза и нейтраль", ComponentKind.PowerPhaseNeutral, "X1");
        AddPalette("Фаза, нейтраль и земля", ComponentKind.PowerPhaseNeutralEarth, "X1");

        // 1. Электропитание -> Трёхфазное
        AddPalette("Три фазы", ComponentKind.PowerThreePhase, "X1");
        AddPalette("Три фазы и земля", ComponentKind.PowerThreePhaseEarth, "X1");
        AddPalette("Три фазы и нейтраль", ComponentKind.PowerThreePhaseNeutral, "X1");
        AddPalette("Три фазы, нейтраль и земля", ComponentKind.PowerThreePhaseNeutralEarth, "X1");

        // 1. Электропитание -> Постоянное
        AddPalette("Плюс DC", ComponentKind.PowerPlus, "XDC1");
        AddPalette("Минус DC", ComponentKind.PowerMinus, "XDC1");
        AddPalette("Земля DC", ComponentKind.PowerDcEarth, "XDC1");

        // 2. Автоматы -> Предохранители
        AddPalette("Предохранитель", ComponentKind.Fuse, "FU1");

        // 2. Автоматы -> Автоматы (включая термореле)
        AddPalette("Автомат 1P", ComponentKind.Breaker1P, "QF1");
        AddPalette("Автомат 1P+N", ComponentKind.Breaker1PN, "QF2");
        AddPalette("Автомат 2P", ComponentKind.Breaker2P, "QF3");
        AddPalette("Автомат 3P", ComponentKind.Breaker3P, "QF4");
        AddPalette("Автомат 3P+N", ComponentKind.Breaker3PN, "QF5");
        AddPalette("Тепловое реле", ComponentKind.ThermalRelay, "F2");

        // 2. Автоматы -> Дифф автоматы (УЗО)
        AddPalette("УЗО 1P+N", ComponentKind.Rcd1PN, "QFD2");
        AddPalette("УЗО 3P+N", ComponentKind.Rcd3PN, "QFD3");

        // 3. Контакторы и переключатели -> Вспомогательные контакты
        AddPalette("Контакт NC", ComponentKind.AuxContactNC, "K1");
        AddPalette("Контакт NO", ComponentKind.AuxContactNO, "K1");
        AddPalette("Контакт NO+NC", ComponentKind.AuxContactNO_NC, "K1");
        AddPalette("CON contact", ComponentKind.ConContact, "K1");

        // 3. Контакторы и переключатели -> Контакты таймера
        AddPalette("Контакт таймера вкл. NO", ComponentKind.TimerOnContactNO, "KT1");
        AddPalette("Контакт таймера вкл. NC", ComponentKind.TimerOnContactNC, "KT1");
        AddPalette("Контакт таймера выкл. NO", ComponentKind.TimerOffContactNO, "KT1");
        AddPalette("Контакт таймера выкл. NC", ComponentKind.TimerOffContactNC, "KT1");
        AddPalette("Контакт таймера вкл/выкл", ComponentKind.TimerOnOffContactNO_NC, "KT1");

        // 3. Контакторы и переключатели -> Контакты термореле
        AddPalette("Термореле NO (97-98)", ComponentKind.OverloadNO, "F1");
        AddPalette("Термореле NC (95-96)", ComponentKind.ThermalRelayAuxNC, "F2");
        AddPalette("Термореле NC+NO (95-96/97-98)", ComponentKind.ThermalRelayAuxNO_NC, "F2");

        // 3. Контакторы и переключатели -> Контакторы
        AddPalette("Контактор 2-полюсный", ComponentKind.Contactor2P, "KM");
        AddPalette("Контактор 3-полюсный", ComponentKind.Contactor3P, "KM");
        AddPalette("Контактор 4-полюсный", ComponentKind.Contactor4P, "KM");

        // 4. Моторы
        AddPalette("Двигатель AC 3~", ComponentKind.AcMotor, "M2");
        AddPalette("Двигатель AC 3~ (Y/Δ)", ComponentKind.AcMotorStarDelta, "M2");
        AddPalette("Двигатель AC 1~", ComponentKind.AcMotor1P, "M3");
        AddPalette("Двигатель DC", ComponentKind.DcMotor, "M1");

        // 5. Кнопки
        AddPalette("Кнопка NO", ComponentKind.PushButtonNO, "S1");
        AddPalette("Кнопка NC", ComponentKind.PushButtonNC, "S0");
        AddPalette("Кнопка NO+NC", ComponentKind.PushButtonNO_NC, "S1");
        AddPalette("Кнопка CON", ComponentKind.PushButtonCon, "S1");

        AddPalette("Переключатель NO", ComponentKind.ToggleSwitchNO, "SA1");
        AddPalette("Переключатель NC", ComponentKind.ToggleSwitchNC, "SA1");
        AddPalette("Переключатель NO+NC", ComponentKind.ToggleSwitchNO_NC, "SA1");
        AddPalette("Переключатель CON", ComponentKind.ToggleSwitchCon, "SA1");
        AddPalette("Crossover switch", ComponentKind.CrossoverSwitch, "SA1");

        AddPalette("Концевик NO", ComponentKind.LimitSwitchNO, "FC1");
        AddPalette("Концевик NC", ComponentKind.LimitSwitchNC, "FC1");

        // 6. Катушки
        AddPalette("Катушка", ComponentKind.Coil, "K1");
        AddPalette("Таймер задержки включения", ComponentKind.TimerOnDelay, "KT1");
        AddPalette("Таймер задержки выключения", ComponentKind.TimerOffDelay, "KT1");
        AddPalette("Таймер вкл/выкл", ComponentKind.TimerOnOffDelay, "KT1");
        AddPalette("Лампа", ComponentKind.Lamp, "H1");
        AddPalette("Лампа мигающая", ComponentKind.BlinkingLamp, "H2");
        AddPalette("Звонок", ComponentKind.Bell, "HA1");
        AddPalette("Сирена", ComponentKind.Siren, "HA2");

        RebuildComponentLibrary();
    }

    private void AddPalette(string title, ComponentKind? kind, string tag, bool hasSubmenu = false)
    {
        _palette.Add(new PaletteItem(title, kind, tag, IsWire: kind is null));
    }

    private static readonly Dictionary<string, string[]> SearchAliases = new()
    {
        // 1-фазные элементы (цепи и мотор)
        ["1~"] = new[] { "monofasico", "monofasica", "monofasicos", "1p", "1fase", "однофазный", "однофазная", "1-фазный", "одна фаза" },
        ["1P"] = new[] { "monofasico", "monofasica", "1p", "однофазный", "однополюсный" },
        ["Двигатель AC 1~"] = new[] { "monofasico", "monofasica", "motor 1~", "однофазный мотор", "однофазный двигатель" },
        ["Фаза и нейтраль"] = new[] { "monofasico", "monofasica", "alimentacion monofasica", "однофазное питание", "фаза и ноль" },

        // 3-фазные элементы
        ["3~"] = new[] { "trifasico", "trifasica", "trifasicos", "3p", "трехфазный", "3-фазный" },
        ["3P"] = new[] { "trifasico", "trifasica", "3p", "трехполюсный" },
        ["Двигатель AC 3~"] = new[] { "trifasico", "trifasica", "motor 3~", "трехфазный мотор", "трехфазный двигатель" },

        // Постоянный ток (DC)
        ["DC"] = new[] { "dc", "direct current", "corriente continua", "постоянный", "постоянный ток" },
        ["Двигатель DC"] = new[] { "motor dc", "motor continua", "двигатель постоянного тока" },

        // Общие категории (без пересечений фазности!)
        ["Таймер"] = new[] { "rele", "relé", "реле", "таймер", "timer", "temporizador", "tiempo", "retardo", "ton", "tof", "kt" },
        ["Термореле"] = new[] { "termico", "térmico", "thermal", "overload", "тепловое реле", "термореле", "реле перегрузки" },
        ["Тепловая защита"] = new[] { "termico", "térmico", "thermal", "overload", "тепловая защита" },
        ["Катушка"] = new[] { "bobina", "coil", "катушка", "km" },
        ["Контактор"] = new[] { "contactor", "контактор", "пускатель", "km" },
        ["Автомат"] = new[] { "breaker", "disyuntor", "interruptor", "mcb", "qf", "автомат" },
        ["Предохранитель"] = new[] { "fuse", "fusible", "предохранитель", "fu" },
        ["УЗО"] = new[] { "rcd", "diferencial", "дифференциал", "узо" },
        ["Кнопка"] = new[] { "button", "pulsador", "кнопка", "start", "stop" },
        ["Переключатель"] = new[] { "switch", "interruptor", "conmutador", "cruzamiento", "переключатель" },
        ["Концевик"] = new[] { "limit", "final de carrera", "концевик", "датчик", "fc" },
        ["Звонок"] = new[] { "bell", "timbre", "звонок", "звук" },
        ["Сирена"] = new[] { "siren", "sirena", "сирена", "звук", "тревога" },
        ["Лампа"] = new[] { "lamp", "lampara", "lámpara", "luz", "лампа", "индикатор" },
        ["Фаза"] = new[] { "phase", "fase", "фаза", "l1", "l2", "l3" },
        ["Нейтраль"] = new[] { "neutral", "neutro", "нейтраль", "ноль" },
        ["Земля"] = new[] { "earth", "ground", "tierra", "pe", "земля" }
    };

    private static string NormalizeSearchText(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var decomposed = input.ToLowerInvariant()
            .Replace('ё', 'е')
            .Replace('й', 'и')
            .Normalize(System.Text.NormalizationForm.FormD);

        var sb = new System.Text.StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    private static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }

   private int ScorePaletteSearch(PaletteItem item, string rawQuery)
    {
        var q = NormalizeSearchText(rawQuery);
        if (string.IsNullOrEmpty(q)) return 0;

        var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return 0;

        var titleNorm = NormalizeSearchText(LocalizedPaletteTitle(item.Title));
        var rawTitleNorm = NormalizeSearchText(item.Title);
        var tagNorm = NormalizeSearchText(item.DefaultTag);

        // Собираем все ключевые слова конкретного элемента
        var keywords = new HashSet<string> { titleNorm, rawTitleNorm, tagNorm };
        foreach (var word in titleNorm.Split(new[] { ' ', '-', '/', '(', ')', '+' }, StringSplitOptions.RemoveEmptyEntries))
            keywords.Add(word);

        foreach (var (prefix, aliases) in SearchAliases)
        {
            if (item.Title.Contains(prefix, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var alias in aliases)
                    keywords.Add(NormalizeSearchText(alias));
            }
        }

        // Если в запросе фраза целиком совпадает с названием
        if (titleNorm == q || rawTitleNorm == q) return 0;
        if (titleNorm.StartsWith(q, StringComparison.Ordinal)) return 1;
        if (titleNorm.Contains(q, StringComparison.Ordinal)) return 2;

        // Строгая AND-проверка: КАЖДЫЙ токен из запроса должен найти подтверждение в ключевых словах
        var totalDistance = 0;
        foreach (var token in tokens)
        {
            var tokenMatched = false;
            var bestTokenDist = int.MaxValue;

            foreach (var kw in keywords)
            {
                if (kw == token || kw.StartsWith(token, StringComparison.Ordinal))
                {
                    tokenMatched = true;
                    bestTokenDist = 0;
                    break;
                }
                if (kw.Contains(token, StringComparison.Ordinal))
                {
                    tokenMatched = true;
                    bestTokenDist = Math.Min(bestTokenDist, 1);
                }
                else if (token.Length >= 4)
                {
                    var maxDiff = token.Length >= 6 ? 2 : 1;
                    if (Math.Abs(kw.Length - token.Length) <= maxDiff)
                    {
                        var d = LevenshteinDistance(token, kw);
                        if (d <= maxDiff)
                        {
                            tokenMatched = true;
                            bestTokenDist = Math.Min(bestTokenDist, d + 2);
                        }
                    }
                }
            }

            // Если хотя бы одно слово из запроса вообще не найдено — исключаем элемент
            if (!tokenMatched)
                return int.MaxValue;

            totalDistance += bestTokenDist;
        }

        // Приоритет элементам, у которых слова запроса есть прямо в названии
        var titleBonus = tokens.All(t => titleNorm.Contains(t, StringComparison.Ordinal)) ? 0 : 5;
        return 10 + totalDistance + titleBonus;
    }

    private void RebuildComponentLibrary()
    {
        if (LibraryCategoriesPanel is null) return;
        LibraryCategoriesPanel.Children.Clear();

        var query = ComponentSearchBox?.Text?.Trim() ?? "";
        var textFg = _darkTheme ? Brush("#E2E8F0") : Brush("#1E293B");
        var mutedFg = _darkTheme ? Brush("#94A3B8") : Brush("#64748B");
        var iconFg = _darkTheme ? Brush("#E2E8F0") : Brush("#010101");
        var btnBg = _darkTheme ? Brush("#2A2F3A") : Brushes.White;
        var cardBg = _darkTheme ? Brush("#1E242E") : Brush("#F8FAFC");
        var cardBorder = _darkTheme ? Brush("#333B48") : Brush("#E2E8F0");

        // Режим поиска (с диакритикой, ассоциациями и опечатками)
        if (!string.IsNullOrEmpty(query))
        {
            static int GetSizeSortKey(PaletteItem item) => item.Kind switch
            {
                ComponentKind.Breaker1P or ComponentKind.BreakerUnifilar or ComponentKind.AcMotor1P => 10,
                ComponentKind.Breaker1PN or ComponentKind.Rcd1PN => 15,
                ComponentKind.Breaker2P or ComponentKind.Contactor2P => 20,
                ComponentKind.Breaker3P or ComponentKind.Contactor3P or ComponentKind.AcMotor => 30,
                ComponentKind.AcMotorStarDelta => 32,
                ComponentKind.Breaker3PN or ComponentKind.Rcd3PN => 35,
                ComponentKind.Contactor4P => 40,
                _ => 0
            };

            var matches = _palette
                .Select((item, index) => (Item: item, Index: index))
                .Where(x => x.Item.Kind is not null)
                .Select(x => (x.Item, x.Index, Score: ScorePaletteSearch(x.Item, query)))
                .Where(x => x.Score < int.MaxValue)
                .OrderBy(x => x.Score)
                .ThenBy(x => GetSizeSortKey(x.Item))
                .ThenBy(x => x.Index)
                .Select(x => x.Item)
                .ToList();

            if (matches.Count == 0)
            {
                LibraryCategoriesPanel.Children.Add(new TextBlock
                {
                    Text = L("Library_Nothing_Found"),
                    Foreground = mutedFg,
                    FontSize = 12,
                    Margin = new Thickness(6, 8)
                });
                UpdateLibraryHeight();
                return;
            }

            foreach (var item in matches)
                LibraryCategoriesPanel.Children.Add(CreateComponentButton(item, textFg, iconFg, btnBg));
            UpdateLibraryHeight();
            return;
        }

        // Обычный режим: независимые раскрывающиеся категории
        foreach (var cat in _categoryStates)
        {
            var container = new Border
            {
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 3)
            };

            var stack = new StackPanel { Spacing = 3 };

            var headerBtn = new Button
            {
                MinWidth = 0,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 5),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
                Foreground = textFg,
                Content = new TextBlock
                {
                    Text = $"{(cat.IsExpanded ? "▾" : "▸")}  {L(cat.LocKey)}",
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12,
                    Foreground = textFg,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            var capturedCat = cat;
            headerBtn.Click += (_, _) =>
            {
                capturedCat.IsExpanded = !capturedCat.IsExpanded;
                RebuildComponentLibrary();
            };
            stack.Children.Add(headerBtn);

            if (cat.IsExpanded)
            {
                if (string.IsNullOrEmpty(capturedCat.SelectedSubcategoryKey))
                {
                    // Показываем подкатегории (иконка + название)
                    var subs = Subcategories.Where(s => s.Category == cat.CategoryKey);
                    foreach (var sub in subs)
                    {
                        var icon = MiniSymbol(sub.IconKind, false);
                        if (icon is Panel iconPanel && cat.CategoryKey is "Контакторы и переключатели" or "Кнопки")
                            SetSymbolStrokeThicknessForDisplay(iconPanel, 1.4);
                        ApplyIconForeground(icon, iconFg, btnBg);

                        var row = new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("Auto,*")
                        };
                        icon.RenderTransform = new ScaleTransform(0.82, 0.82);
                        icon.Margin = new Thickness(0, 0, 6, 0);
                        Grid.SetColumn(icon, 0);
                        row.Children.Add(icon);

                        var subLabel = new TextBlock
                        {
                            Text = L(sub.LocKey),
                            Foreground = textFg,
                            FontSize = 11,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        Grid.SetColumn(subLabel, 1);
                        row.Children.Add(subLabel);

                        var subBtn = new Button
                        {
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            MinWidth = 0,
                            Padding = new Thickness(6, 4),
                            Foreground = textFg,
                            Content = row
                        };
                        ToolTip.SetTip(subBtn, L(sub.LocKey));

                        var capturedSubKey = sub.Key;
                        subBtn.Click += (_, _) =>
                        {
                            capturedCat.SelectedSubcategoryKey = capturedSubKey;
                            RebuildComponentLibrary();
                        };
                        stack.Children.Add(subBtn);
                    }
                }
                else
                {
                    // Выбрана подкатегория: кнопка "<" для возврата + её элементы
                    var subDef = Subcategories.FirstOrDefault(s => s.Key == capturedCat.SelectedSubcategoryKey);

                   var backHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                    var backBtn = new Button
                    {
                        Content = "‹",
                        Width = 24,
                        Height = 24,
                        Padding = new Thickness(0),
                        FontSize = 14,
                        FontWeight = FontWeight.Bold,
                        Foreground = textFg,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        VerticalContentAlignment = VerticalAlignment.Center
                    };
                    backBtn.Classes.Add("pal");
                    backBtn.Click += (_, _) =>
                    {
                        capturedCat.SelectedSubcategoryKey = null;
                        RebuildComponentLibrary();
                    };
                    ToolTip.SetTip(backBtn, L("Back"));
                    Grid.SetColumn(backBtn, 0);
                    backHeader.Children.Add(backBtn);

                    var subTitle = new TextBlock
                    {
                        Text = subDef is not null ? L(subDef.LocKey) : "",
                        Foreground = _darkTheme ? Brush("#93C5FD") : Brush("#1D4ED8"), // подсветка кликабельного заголовка
                        FontSize = 12,
                        FontWeight = FontWeight.SemiBold,
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Cursor = new Cursor(StandardCursorType.Hand)
                    };
                    subTitle.PointerPressed += (_, ev) =>
                    {
                        if (!ev.GetCurrentPoint(subTitle).Properties.IsLeftButtonPressed) return;
                        capturedCat.SelectedSubcategoryKey = null;
                        RebuildComponentLibrary();
                        ev.Handled = true;
                    };
                    ToolTip.SetTip(subTitle, L("Back"));
                    Grid.SetColumn(subTitle, 1);
                    backHeader.Children.Add(subTitle);
                    stack.Children.Add(backHeader);

                    var items = _palette.Where(p => SubcategoryFor(p.Title) == capturedCat.SelectedSubcategoryKey);
                    foreach (var item in items)
                        stack.Children.Add(CreateComponentButton(item, textFg, iconFg, btnBg));
                }
            }

            container.Child = stack;
            LibraryCategoriesPanel.Children.Add(container);
        }

        UpdateLibraryHeight();
    }

    private Button CreateComponentButton(PaletteItem item, IBrush textFg, IBrush iconFg, IBrush btnBg)
    {
        var symbol = MiniSymbol(item.Kind, item.IsWire);
        if (symbol is Panel symbolPanel && SubcategoryFor(item.Title) is "Contacts_Aux" or "Contacts_Timer" or "Contacts_Thermal" or "Contacts_Contactor" or "Buttons_Push" or "Buttons_Switch" or "Buttons_Limit")
            SetSymbolStrokeThicknessForDisplay(symbolPanel, 1.4);
        ApplyIconForeground(symbol, iconFg, btnBg);

        symbol.RenderTransform = new ScaleTransform(0.82, 0.82);
        symbol.Margin = new Thickness(0, 0, 6, 0);

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*")
        };
        Grid.SetColumn(symbol, 0);
        body.Children.Add(symbol);

        var itemLabel = new TextBlock
        {
            Text = LocalizedPaletteTitle(item.Title),
            Foreground = textFg,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(itemLabel, 1);
        body.Children.Add(itemLabel);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinWidth = 0,
            Padding = new Thickness(5, 2),
            Foreground = textFg,
            Content = body
        };
        ToolTip.SetTip(btn, LocalizedPaletteTitle(item.Title));

        if (item.Kind is ComponentKind kind)
        {
            btn.AddHandler(InputElement.PointerPressedEvent, (object? _, PointerPressedEventArgs e) =>
            {
                if (!e.GetCurrentPoint(btn).Properties.IsLeftButtonPressed) return;
                _paletteMouseDownPoint = e.GetPosition(btn);
                _paletteDragItem = item;
            }, RoutingStrategies.Tunnel);

            btn.AddHandler(InputElement.PointerMovedEvent, async (object? _, PointerEventArgs e) =>
            {
                if (_simulator.IsRunning || !e.GetCurrentPoint(btn).Properties.IsLeftButtonPressed ||
                    _paletteMouseDownPoint is not Point start || _paletteDragItem is null) return;
                var current = e.GetPosition(btn);
                if (Math.Abs(current.X - start.X) < 4 && Math.Abs(current.Y - start.Y) < 4) return;
                var dragItem = _paletteDragItem;
                _paletteMouseDownPoint = null;
                _paletteDragItem = null;
                _dragInFlight = dragItem;
                DisableHandMode();
                try
                {
                    var data = new DataObject();
                    data.Set("circuitforge/palette-item", dragItem.Title);
                    await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
                }
                finally
                {
                    _dragInFlight = null;
                    _dragOverCanvas = false;
                    Redraw();
                }
            }, RoutingStrategies.Tunnel);

            btn.Click += (_, _) =>
            {
                if (_simulator.IsRunning)
                {
                    StatusText.Text = L("Sim_Stop_First");
                    return;
                }
                DisableHandMode();
                _wireMode = false;
                _wireStart = null;
                ClearLineChain();
                _drawingShapeStart = null;
                _placingKind = kind;
                _placingRotation = ComponentTerminals.IsPowerMarker(kind) ? 90 : 0;
                _selected = null;
                _selectedComponentIds.Clear();
                _selectedWireId = null;
                StatusText.Text = L("Preview_Status", LocalizedPaletteTitle(item.Title));
                Redraw();
            };
        }

        return btn;
    }
    

    private static void DrawSwitchBlade(Canvas group, double x, double upperY, double lowerY,
        IBrush stroke, bool closed, double openOffset, double thickness)
    {
        if (closed)
        {
            const double closedOffset = 10.0;
            var topY = upperY - 3.0;
            var topX = x - closedOffset * ((lowerY - topY) / (lowerY - upperY));
            AddLine(group, x - closedOffset, upperY, x, upperY, stroke, thickness);
            AddLine(group, topX, topY, x, lowerY, stroke, thickness);
        }
        else
        {
            AddLine(group, x - openOffset, upperY + 3, x, lowerY, stroke, thickness);
        }
    }

   private static void DrawBreakerReleaseGlyph(Canvas group, double x, bool closed, double openOffset, IBrush stroke)
    {
        var openTripX = x - openOffset * ((50.0 - 28.0) / (50.0 - 20.0));
        var openMagnetX = x - openOffset * ((50.0 - 37.0) / (50.0 - 20.0));
        var closedTripX = x - 10.0 * ((50.0 - 28.0) / (50.0 - 17.0));
        var closedMagnetX = x - 10.0 * ((50.0 - 37.0) / (50.0 - 17.0));

        var tripX = closed ? closedTripX : openTripX;
        var magnetX = closed ? closedMagnetX : openMagnetX;
        var shift = closed ? ((closedTripX - openTripX) + (closedMagnetX - openMagnetX)) / 2.0 : 0.0;

        group.Children.Add(new Polyline
        {
            Points = new PointCollection
            {
                new(x - 45 + shift, 41), new(x - 33 + shift, 37), new(x - 36 + shift, 28),
                new(x - 24 + shift, 24), new(x - 21 + shift, 32), new(tripX, 28)
            },
            Stroke = stroke, StrokeThickness = 1.5
        });
        group.Children.Add(new Line
        {
            StartPoint = new Point(x - 35 + shift, 46),
            EndPoint = new Point(magnetX, 37),
            Stroke = stroke, StrokeThickness = 1.5
        });
        group.Children.Add(new Polygon
        {
            Points = new PointCollection { new(x - 41 + shift, 49), new(x - 36 + shift, 42), new(x - 33 + shift, 50) },
            Fill = stroke, Stroke = stroke, StrokeThickness = 0.8
        });
    }

    private static void ApplyIconForeground(object? element, IBrush fg, IBrush bg)
    {
        if (element is Avalonia.Controls.Shapes.Shape shape)
        {
            if (shape.Fill is ISolidColorBrush fillBrush && fillBrush.Color != Colors.Transparent)
            {
                if (shape.Tag is "BgFill" || fillBrush.Color == Colors.White)
                {
                    shape.Tag = "BgFill";
                    shape.Fill = bg;
                }
                else
                {
                    shape.Fill = fg;
                }
            }
            if (shape.Stroke is ISolidColorBrush strokeBrush && strokeBrush.Color != Colors.Transparent)
                shape.Stroke = fg;
        }
        else if (element is TextBlock tb)
        {
            tb.Foreground = fg;
        }
        else if (element is Panel panel)
        {
            foreach (var child in panel.Children)
                ApplyIconForeground(child, fg, bg);
        }
    }


    private static void DrawContactSymbol(
        Canvas group,
        IBrush stroke,
        bool closed,
        ComponentKind kind,
        string upperNumber,
        string lowerNumber,
        bool drawActuator = true,
        double contactThickness = 2.2,
        bool showTerminalNumbers = true,
        double terminalNumberX = 39)
    {
        bool isPushButton = kind is ComponentKind.PushButtonNO or ComponentKind.PushButtonNC;
        bool isToggleSwitch = kind is ComponentKind.ToggleSwitchNO or ComponentKind.ToggleSwitchNC;
        bool isNormallyClosed = kind is ComponentKind.PushButtonNC or ComponentKind.AuxContactNC
            or ComponentKind.ToggleSwitchNC or ComponentKind.OverloadNC;
        bool isPressed = isNormallyClosed ? !closed : closed;

        // Match the supplied reference drawing:
        // upper fixed contact on the right, slanted moving blade on the left,
        // lower vertical terminal, and a horizontal dashed E actuator on the left.
        AddLine(group, 50, 2, 50, 21, stroke, contactThickness);
        AddLine(group, 50, 38, 50, 62, stroke, contactThickness);

        if (isNormallyClosed)
        {
            // Keep the NC blade fixed; pressing/opening it only removes the bridge.
            AddLine(group, 58, 21, 50, 38, stroke, contactThickness);
            if (closed) AddLine(group, 50, 21, 58, 21, stroke, contactThickness);
        }
        else if (closed)
        {
            // A closed NO uses the same appearance as a closed NC.
            AddLine(group, 56, 21, 50, 38, stroke, contactThickness);
            AddLine(group, 50, 21, 56, 21, stroke, contactThickness);
        }
        else
            AddLine(group, 38, 20, 50, 38, stroke, contactThickness);

        if ((isPushButton || isToggleSwitch) && drawActuator)
        {
            var actuatorShift = isPressed ? 3.0 : 0.0;
            group.Children.Add(new Line
            {
                StartPoint = new Point((isToggleSwitch ? 21 : 26) + actuatorShift, 28),
                EndPoint = new Point(43 + actuatorShift, 28),
                Stroke = stroke,
                StrokeThickness = 1.7,
                StrokeDashArray = new DoubleCollection { 3.0, 3.0 },
                IsHitTestVisible = false
            });

            if (isPushButton)
            {
                var eLabel = new TextBlock
                {
                    Text = "E",
                    Foreground = stroke,
                    FontSize = 13,
                    FontStyle = FontStyle.Italic,
                    Tag = "NoZoom"
                };
                Canvas.SetLeft(eLabel, 15 + actuatorShift);
                Canvas.SetTop(eLabel, 18);
                group.Children.Add(eLabel);
            }
            else
            {
                // Ступенька переключателя (как на символах CADe SIMU)
                group.Children.Add(new Polyline
                {
                    Points = new PointCollection
                    {
                        new(22 + actuatorShift, 22),
                        new(18 + actuatorShift, 22),
                        new(18 + actuatorShift, 34),
                        new(14 + actuatorShift, 34)
                    },
                    Stroke = stroke,
                    StrokeThickness = 1.7,
                    IsHitTestVisible = false
                });
            }
        }

        if (showTerminalNumbers)
        {
            var isLeftSide = terminalNumberX < 50;
            var textX = isLeftSide ? terminalNumberX - 13 : terminalNumberX;

            var upper = new TextBlock
            {
                Text = upperNumber,
                Foreground = stroke,
                FontSize = 10,
                Width = 20,
                TextAlignment = isLeftSide ? TextAlignment.Right : TextAlignment.Left
            };
            Canvas.SetLeft(upper, textX);
            Canvas.SetTop(upper, 3);
            group.Children.Add(upper);

            var lower = new TextBlock
            {
                Text = lowerNumber,
                Foreground = stroke,
                FontSize = 10,
                Width = 20,
                TextAlignment = isLeftSide ? TextAlignment.Right : TextAlignment.Left
            };
            Canvas.SetLeft(lower, textX);
            Canvas.SetTop(lower, 49);
            group.Children.Add(lower);
        }
    }

    private static void DrawToggleSwitchSymbol(
        Canvas group,
        IBrush stroke,
        bool closed,
        string leftNumber,
        string rightNumber,
        double centerX = 50,
        double terminalHalfSpan = 40,
        double leverTopY = 0)
    {
        const double contactY = 32;
        const double contactRadius = 3;
        var contactOffset = terminalHalfSpan / 2;
        var leftTerminal = centerX - terminalHalfSpan;
        var rightTerminal = centerX + terminalHalfSpan;
        var leftContact = centerX - contactOffset;
        var rightContact = centerX + contactOffset;
        AddLine(group, leftTerminal, contactY, leftContact - contactRadius, contactY, stroke, 2.2);
        AddLine(group, rightContact + contactRadius, contactY, rightTerminal, contactY, stroke, 2.2);
        foreach (var x in new[] { leftContact, rightContact })
        {
            group.Children.Add(new Ellipse { Width = contactRadius * 2, Height = contactRadius * 2, Stroke = stroke, StrokeThickness = 2, Fill = Brushes.White });
            Canvas.SetLeft(group.Children[^1], x - contactRadius);
            Canvas.SetTop(group.Children[^1], contactY - contactRadius);
        }

        var bridgeY = closed ? 35.0 : 20.0;
        AddLine(group, leftContact, bridgeY, rightContact, bridgeY, stroke, 2.2);
        AddLine(group, centerX, leverTopY, centerX, bridgeY, stroke, 2.2);
        AddTerminalNumber(group, leftNumber, leftTerminal - 5, 43, stroke);
        AddTerminalNumber(group, rightNumber, rightTerminal - 3, 43, stroke);
    }

    private static void DrawThermalRelayContactMark(Canvas group, IBrush stroke, double shift)
    {
        AddLine(group, 25 + shift, 20, 31 + shift, 20, stroke, 1.8); // было 33, 39
        AddLine(group, 25 + shift, 20, 25 + shift, 29, stroke, 1.8);
        AddLine(group, 31 + shift, 20, 31 + shift, 29, stroke, 1.8);
        group.Children.Add(new Line
        {
            StartPoint = new Point(31 + shift, 24),
            EndPoint = new Point(50 + shift, 24), // было 39 -> 58
            Stroke = stroke, StrokeThickness = 1.6,
            StrokeDashArray = new DoubleCollection { 2.0, 2.0 }, IsHitTestVisible = false
        });
        AddLine(group, 63, 22, 63, 29, stroke, 2.2); // было 71
        AddLine(group, 63, 29, 70, 29, stroke, 2.2); // было 71, 78
        AddLine(group, 70, 29, 70, 36, stroke, 2.2);
        AddLine(group, 70, 36, 63, 36, stroke, 2.2);
        AddLine(group, 63, 36, 63, 43, stroke, 2.2);
    }
    private static void DrawThermalRelayPairMark(Canvas group, IBrush stroke, double shift)
    {
        AddLine(group, 7 + shift, 25, 7 + shift, 34, stroke, 1.8);
        AddLine(group, 7 + shift, 25, 13 + shift, 25, stroke, 1.8);
        AddLine(group, 13 + shift, 25, 13 + shift, 34, stroke, 1.8);
        group.Children.Add(new Line
        {
            StartPoint = new Point(13 + shift, 29),
            EndPoint = new Point(64 + shift, 29), 
            Stroke = stroke, StrokeThickness = 1.6,
            StrokeDashArray = new DoubleCollection { 2.0, 2.0 }, IsHitTestVisible = false
        });
        AddLine(group, 83, 22, 83, 29, stroke, 2.2); 
        AddLine(group, 83, 29, 90, 29, stroke, 2.2);
        AddLine(group, 90, 29, 90, 36, stroke, 2.2);
        AddLine(group, 90, 36, 83, 36, stroke, 2.2);
        AddLine(group, 83, 36, 83, 43, stroke, 2.2);
    }

    private static void DrawCrossoverSwitch(Canvas group, IBrush stroke, bool crossed)
    {
        const double leftContactX = 25;
        const double rightContactX = 75;
        const double upperY = 22;
        const double lowerY = 42;
        AddLine(group, 10, upperY, 22, upperY, stroke, 2.2);
        AddLine(group, 10, lowerY, 22, lowerY, stroke, 2.2);
        AddLine(group, 78, upperY, 90, upperY, stroke, 2.2);
        AddLine(group, 78, lowerY, 90, lowerY, stroke, 2.2);
        foreach (var point in new[] { new Point(leftContactX, upperY), new Point(leftContactX, lowerY), new Point(rightContactX, upperY), new Point(rightContactX, lowerY) })
        {
            group.Children.Add(new Ellipse { Width = 6, Height = 6, Stroke = stroke, StrokeThickness = 2, Fill = Brushes.White });
            Canvas.SetLeft(group.Children[^1], point.X - 3);
            Canvas.SetTop(group.Children[^1], point.Y - 3);
        }
        if (!crossed)
        {
            AddLine(group, leftContactX + 3, upperY, rightContactX - 3, upperY, stroke, 2.2);
            AddLine(group, leftContactX + 3, lowerY, rightContactX - 3, lowerY, stroke, 2.2);
        }
        else
        {
            AddLine(group, leftContactX + 3, upperY, rightContactX - 3, lowerY, stroke, 2.2);
            AddLine(group, leftContactX + 3, lowerY, rightContactX - 3, upperY, stroke, 2.2);
        }
        AddLine(group, 50, 2, 50, 12, stroke, 2.2);
        AddLine(group, 40, 12, 60, 12, stroke, 2.2);
        AddTerminalNumber(group, "1", 4, 2, stroke);
        AddTerminalNumber(group, "2", 4, 48, stroke);
        AddTerminalNumber(group, "3", 88, 2, stroke);
        AddTerminalNumber(group, "4", 88, 48, stroke);
    }

    private static void DrawChangeoverContact(Canvas group, IBrush stroke, bool energized, bool isButton = false, bool pressed = false)
    {
        AddLine(group, 50, 2, 50, 20, stroke, 2.2);
        AddLine(group, 30, 38, 30, 62, stroke, 2.2); 
        AddLine(group, 70, 38, 70, 62, stroke, 2.2);   
        AddLine(group, 30, 38, 38, 38, stroke, 2.2);   
        AddLine(group, 62, 38, 70, 38, stroke, 2.2); 
        AddLine(group, 50, 20, energized ? 62 : 38, 38, stroke, 2.2);

        if (isButton)
        {
            var actuatorShift = pressed ? 3.0 : 0.0;
            group.Children.Add(new Line
            {
                StartPoint = new Point(26 + actuatorShift, 28),
                EndPoint = new Point(43 + actuatorShift, 28),
                Stroke = stroke,
                StrokeThickness = 1.7,
                StrokeDashArray = new DoubleCollection { 3.0, 3.0 },
                IsHitTestVisible = false
            });
            var eLabel = new TextBlock
            {
                Text = "E",
                Foreground = stroke,
                FontSize = 13,
                FontStyle = FontStyle.Italic,
                IsHitTestVisible = false,
                Tag = "NoZoom"
            };
            Canvas.SetLeft(eLabel, 15 + actuatorShift);
            Canvas.SetTop(eLabel, 18);
            group.Children.Add(eLabel);
        }

        AddTerminalNumber(group, "11", 54, 0, stroke);
        AddTerminalNumber(group, "12", 12, 39, stroke);
        AddTerminalNumber(group, "14", 73, 39, stroke);
    }

    private static void AddTerminalNumber(Canvas group, string number, double x, double y, IBrush stroke)
    {
        var label = new TextBlock
        {
            Text = number,
            Foreground = stroke,
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            RenderTransform = new ScaleTransform(1.15, 1.0), // делает цифры шире, убирая сплюснутость
            RenderTransformOrigin = RelativePoint.TopLeft,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        group.Children.Add(label);
    }

    private static Line AddLine(Canvas canvas, double x1, double y1, double x2, double y2, IBrush stroke, double thickness)
    {
        var line = new Line { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2), Stroke = stroke, StrokeThickness = thickness };
        canvas.Children.Add(line);
        return line;
    }

    private sealed record BlinkingLampVisual(
        Guid ComponentId,
        Ellipse Halo,
        Ellipse Bulb,
        Line[] Lines,
        Polyline SignalLine,
        IBrush OffStroke,
        IBrush OnStroke);

    private static string FriendlyName(ComponentKind kind) => L(kind switch
    {
        ComponentKind.BreakerUnifilar => "Comp_BreakerUnifilar",
        ComponentKind.Bell => "Comp_Bell",
        ComponentKind.Siren => "Comp_Siren",
        ComponentKind.Fuse => "Comp_Fuse",
        ComponentKind.TimerOnContactNO => "Comp_TimerOnContactNO",
        ComponentKind.TimerOnContactNC => "Comp_TimerOnContactNC",
        ComponentKind.TimerOffContactNO => "Comp_TimerOffContactNO",
        ComponentKind.TimerOffContactNC => "Comp_TimerOffContactNC",
        ComponentKind.TimerOnOffContactNO_NC => "Comp_TimerOnOffContactNO_NC",
        ComponentKind.TimerOnDelay => "Comp_TimerOnDelay",
        ComponentKind.TimerOffDelay => "Comp_TimerOffDelay",
        ComponentKind.TimerOnOffDelay => "Comp_TimerOnOffDelay",
        ComponentKind.LimitSwitchNO => "Comp_LimitSwitchNO",
        ComponentKind.LimitSwitchNC => "Comp_LimitSwitchNC",
        ComponentKind.PushButtonNO => "Comp_PushButtonNO",
        ComponentKind.PushButtonNC => "Comp_PushButtonNC",
        ComponentKind.PushButtonNO_NC => "Comp_PushButtonNO_NC",
        ComponentKind.PushButtonCon => "Comp_PushButtonCon",
        ComponentKind.ToggleSwitchNO => "Comp_ToggleSwitchNO",
        ComponentKind.ToggleSwitchNC => "Comp_ToggleSwitchNC",
        ComponentKind.ToggleSwitchNO_NC => "Comp_ToggleSwitchNO_NC",
        ComponentKind.ToggleSwitchCon => "Comp_ToggleSwitchCon",
        ComponentKind.CrossoverSwitch => "Comp_CrossoverSwitch",
        ComponentKind.OverloadNO => "Comp_OverloadNO",
        ComponentKind.ThermalRelayAuxNC => "Comp_ThermalRelayAuxNC",
        ComponentKind.ThermalRelayAuxNO_NC => "Comp_ThermalRelayAuxNO_NC",
        ComponentKind.AuxContactNO => "Comp_AuxContactNO",
        ComponentKind.AuxContactNC => "Comp_AuxContactNC",
        ComponentKind.AuxContactNO_NC => "Comp_AuxContactNO_NC",
        ComponentKind.ConContact => "Comp_ConContact",
        ComponentKind.OverloadNC => "Comp_OverloadNC",
        ComponentKind.Coil => "Comp_Coil",
        ComponentKind.Supply24V => "Comp_Supply24V",
        ComponentKind.AcSupply => "Comp_AcSupply",
        ComponentKind.Lamp => "Comp_Lamp",
        ComponentKind.BlinkingLamp => "Comp_BlinkingLamp",
        ComponentKind.Motor => "Comp_Motor",
        ComponentKind.DcMotor => "Comp_DcMotor",
        ComponentKind.AcMotor => "Comp_AcMotor",
        ComponentKind.AcMotor1P => "Comp_AcMotor1P",
        ComponentKind.AcMotorStarDelta => "Comp_AcMotorStarDelta",
        ComponentKind.CircuitBreaker => "Comp_CircuitBreaker",
        ComponentKind.DifferentialBreaker => "Comp_DifferentialBreaker",
        ComponentKind.Breaker1P => "Comp_Breaker1P",
        ComponentKind.Breaker1PN => "Comp_Breaker1PN",
        ComponentKind.Breaker2P => "Comp_Breaker2P",
        ComponentKind.Breaker3P => "Comp_Breaker3P",
        ComponentKind.Breaker3PN => "Comp_Breaker3PN",
        ComponentKind.Rcd1PN => "Comp_Rcd1PN",
        ComponentKind.Rcd3PN => "Comp_Rcd3PN",
        ComponentKind.ThermalRelay => "Comp_ThermalRelay",
        ComponentKind.Contactor2P => "Comp_Contactor2P",
        ComponentKind.Contactor3P => "Comp_Contactor3P",
        ComponentKind.Contactor4P => "Comp_Contactor4P",
        ComponentKind.PowerPhase => "Comp_PowerPhase",
        ComponentKind.PowerNeutral => "Comp_PowerNeutral",
        ComponentKind.PowerEarth => "Comp_PowerEarth",
        ComponentKind.PowerPhaseNeutral => "Comp_PowerPhaseNeutral",
        ComponentKind.PowerPhaseNeutralEarth => "Comp_PowerPhaseNeutralEarth",
        ComponentKind.PowerThreePhase => "Comp_PowerThreePhase",
        ComponentKind.PowerThreePhaseEarth => "Comp_PowerThreePhaseEarth",
        ComponentKind.PowerThreePhaseNeutral => "Comp_PowerThreePhaseNeutral",
        ComponentKind.PowerThreePhaseNeutralEarth => "Comp_PowerThreePhaseNeutralEarth",
        ComponentKind.PowerPlus => "Comp_PowerPlus",
        ComponentKind.PowerMinus => "Comp_PowerMinus",
        ComponentKind.PowerDcEarth => "Comp_PowerDcEarth",
        _ => kind.ToString()
    });

    private static double Snap(double value) => Math.Round(value / GridSize) * GridSize;
    private string NextTag(string prefix)
    {
        var used = _project.Components.Select(c => c.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stem = prefix.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (!used.Contains(stem)) return stem;
        for (int i = 1; i < 1000; i++) if (!used.Contains(stem + i)) return stem + i;
        return prefix + Guid.NewGuid().ToString("N")[..4];
    }

    private string GetPlacementTag(ComponentKind kind, string defaultTag)
    {
        if (kind is ComponentKind.TimerOnContactNO or ComponentKind.TimerOnContactNC
            or ComponentKind.TimerOffContactNO or ComponentKind.TimerOffContactNC
            or ComponentKind.TimerOnOffContactNO_NC)
        {
            var timer = _project.Components.LastOrDefault(c =>
                c.Kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay);
            return timer is not null ? timer.Tag : "KT1";
        }
        if (kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay)
            return NextTimerTag();
        if (kind == ComponentKind.Coil)
        {
            // Coils use the K, K1, K2... sequence.
            return NextRelayTag();
        }

        if (kind is ComponentKind.OverloadNO or ComponentKind.ThermalRelayAuxNC or ComponentKind.ThermalRelayAuxNO_NC)
        {
            var relay = _project.Components.LastOrDefault(c => c.Kind == ComponentKind.ThermalRelay);
            if (relay is not null) return relay.Tag;
        }

        return NextTag(defaultTag);
    }

    private string NextTimerTag()
{
    var used = _project.Components
        .Where(c => c.Kind is ComponentKind.TimerOnDelay or ComponentKind.TimerOffDelay or ComponentKind.TimerOnOffDelay)
        .Select(c => c.Tag)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    for (var i = 1; i < 1000; i++)
    {
        var candidate = $"KT{i}";
        if (!used.Contains(candidate)) return candidate;
    }
    return "KT" + Guid.NewGuid().ToString("N")[..4];
}

    private string NextRelayTag()
    {
        var usedCoilTags = _project.Components
            .Where(c => c.Kind == ComponentKind.Coil)
            .Select(c => c.Tag)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!usedCoilTags.Contains("K")) return "K";
        for (var i = 1; i < 1000; i++)
        {
            var candidate = "K" + i;
            if (!usedCoilTags.Contains(candidate)) return candidate;
        }
        return "K" + Guid.NewGuid().ToString("N")[..4];
    }

    private void RefreshSelectedStatus()
    {
        if (_selected is null) return;
        var label = FriendlyName(_selected.Kind);
        if (_simulator.IsRunning) label += " · " + _simulator.GetState(_selected.Id);
        StatusText.Text = L("Selected_Status", _selected.Tag, label);
    }

   
private void UpdateSimulationButtons()
{
    RunButton.IsVisible = !_simulator.IsRunning;
    StopButton.IsVisible = _simulator.IsRunning;

    RunButton.IsEnabled = !_simulator.IsRunning;
    StopButton.IsEnabled = _simulator.IsRunning;

    if (_simulator.IsRunning)
    {
        if (SimIndicatorDot is not null)
            SimIndicatorDot.Fill = Brush("#22C55E");
        if (SimIndicatorGlow is not null)
            SimIndicatorGlow.Fill = Brush("#22C55E");
        if (SimIndicatorText is not null)
        {
            SimIndicatorText.Text = L("Sim_Badge_Running");
            SimIndicatorText.Foreground = Brush(_darkTheme ? "#4ADE80" : "#16A34A");
        }
        _simPulsePhase = 0;
        _simPulseTimer.Start();
    }
    else
    {
        _simPulseTimer.Stop();
        ResetSimIndicator();
    }

    StatusText.Text = _simulator.IsRunning
        ? _simulator.Message
        : L("Sim_Stopped");
}

private void UpdateSimPulse()
{
    if (!_simulator.IsRunning)
    {
        _simPulseTimer.Stop();
        ResetSimIndicator();
        return;
    }

    _simPulsePhase = (_simPulsePhase + 0.17) % (Math.PI * 2.0);
    var t = (Math.Sin(_simPulsePhase) + 1.0) / 2.0;

    if (SimIndicatorGlow is not null)
    {
        SimIndicatorGlow.Opacity = 0.10 + 0.55 * t;
        if (SimIndicatorGlow.RenderTransform is ScaleTransform st)
        {
            var scale = 0.85 + 0.50 * t;
            st.ScaleX = scale;
            st.ScaleY = scale;
        }
    }

    if (SimIndicatorDot is not null)
    {
        SimIndicatorDot.Opacity = 0.75 + 0.25 * t;
    }
}

private void ResetSimIndicator()
{
    if (SimIndicatorGlow is not null)
    {
        SimIndicatorGlow.Opacity = 0;
        if (SimIndicatorGlow.RenderTransform is ScaleTransform st)
        {
            st.ScaleX = 1.0;
            st.ScaleY = 1.0;
        }
    }
    if (SimIndicatorDot is not null)
    {
        SimIndicatorDot.Opacity = 1.0;
        SimIndicatorDot.Fill = Brush("#94A3B8");
    }
    if (SimIndicatorText is not null)
    {
        SimIndicatorText.Text = L("Sim_Badge_Stopped");
        SimIndicatorText.Foreground = Brush("#94A3B8");
    }
}


   private void Run_Click(object sender, RoutedEventArgs e)
    {
        _placingKind = null; _wireMode = false; _wireStart = null;
        ClearLineChain();
        _drawingShapeStart = null;
        _stickyShortCircuitMessage = null;
        _shortCircuitCalloutDismissed = false;
        ResetVoltageProbe();
        if (ShortCircuitCallout is not null) ShortCircuitCallout.IsVisible = false;

        _simulator.Start(_project);
        _blinkOn = true;
        _currentDotOffset = 0;
        _acFlowPhase = 0;
        _currentFlowTickCount = 0;
        _blinkTimer.Start();
        _currentFlowTimer.Start();
        _timerSimTimer.Start();
        UpdateSimulationButtons();
        SetPanelsForSimulation(true);
        Redraw();
        CheckAndNotifyShortCircuit();
        StatusText.Text = _simulator.Message;
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_pressedButtonId is Guid id) _simulator.SetButtonsByTag(id, false, _project);
        _pressedButtonId = null;
        ReleaseCapture();
        _simulator.Stop();

        _stickyShortCircuitMessage = null;
        _shortCircuitCalloutDismissed = false;
        ResetVoltageProbe();
        if (ShortCircuitCallout is not null) ShortCircuitCallout.IsVisible = false;

        UpdateSimulationButtons();
        SetPanelsForSimulation(false);
        Redraw();
        _blinkTimer.Stop();
        _blinkOn = true;
        _currentFlowTimer.Stop();
        _timerSimTimer.Stop();
        _currentDotOffset = 0;
        _acFlowPhase = 0;
        _currentFlowTickCount = 0;
        StatusText.Text = L("Sim_Stopped_Edit_Ready");
    }

    private void New_Click(object? sender, RoutedEventArgs e)
    {
        if (_simulator.IsRunning) _simulator.Stop();
        NewProject();
    }

    private void FileMenu_Click(object? sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var create = new MenuItem { Header = L("Menu_New") };
        create.Click += New_Click;
        menu.Items.Add(create);
        var open = new MenuItem { Header = L("Menu_Open") };
        open.Click += Open_Click;
        menu.Items.Add(open);
        var save = new MenuItem { Header = L("Menu_Save") };
        save.Click += Save_Click;
        menu.Items.Add(save);
        var exportPng = new MenuItem { Header = L("MenuExportPng") };
        exportPng.Click += ExportPng_Click;
        menu.Items.Add(exportPng);
        menu.Open((Control)sender!);
    }

    private void FitView_Click(object? sender, RoutedEventArgs e)
    {
        FitSchematicToViewport();
        _gridLayer?.SetZoom(_zoom);
        ZoomStatusText.Text = $"{Math.Round(_zoom * 100)}%";
        Redraw();
    }

    private async void ExportPng_Click(object? sender, RoutedEventArgs e)
    {
        if (_project.Components.Count == 0 && _project.Wires.Count == 0)
        {
            StatusText.Text = L("Export_Empty");
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Экспорт схемы в PNG",
            SuggestedFileName = _activeTab?.DisplayTitle ?? "scheme",
            DefaultExtension = "png",
            ShowOverwritePrompt = true,
            FileTypeChoices = new[]
            {
                new FilePickerFileType("PNG Image (*.png)") { Patterns = new[] { "*.png" } }
            }
        });

        var path = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        var points = new List<Point>();
        foreach (var c in _project.Components)
        {
            var halfW = c.CustomWidth > 0 ? c.CustomWidth / 2.0 : 60;
            var halfH = c.CustomHeight > 0 ? c.CustomHeight / 2.0 : 45;
            points.Add(new Point(c.X - halfW, c.Y - halfH));
            points.Add(new Point(c.X + halfW, c.Y + halfH));
        }
        foreach (var wire in _project.Wires)
        {
            if (wire.Waypoints is null) continue;
            points.AddRange(wire.Waypoints.Select(p => new Point(p.X, p.Y)));
        }
        if (points.Count == 0) return;

        const double scale = 3.0; // 288 DPI — чёткий экспорт без грубых пикселей
        const double padding = 32;
        var canvasW = Math.Max(1, (int)Math.Ceiling(double.IsNaN(SchematicCanvas.Width) ? 3000 : SchematicCanvas.Width));
        var canvasH = Math.Max(1, (int)Math.Ceiling(double.IsNaN(SchematicCanvas.Height) ? 2000 : SchematicCanvas.Height));

        var minX = Math.Clamp(Math.Floor(points.Min(p => p.X) - padding), 0, canvasW - 1);
        var minY = Math.Clamp(Math.Floor(points.Min(p => p.Y) - padding), 0, canvasH - 1);
        var maxX = Math.Clamp(Math.Ceiling(points.Max(p => p.X) + padding), minX + 100, canvasW);
        var maxY = Math.Clamp(Math.Ceiling(points.Max(p => p.Y) + padding), minY + 100, canvasH);
        var outW = maxX - minX;
        var outH = maxY - minY;

        // Рендерим только нужную область до maxX/maxY, чтобы экономить память при 3x
        var renderW = (int)Math.Ceiling(maxX);
        var renderH = (int)Math.Ceiling(maxY);

        var previousTransform = SchematicCanvas.RenderTransform;
        var gridWasVisible = _gridLayer?.IsVisible ?? false;

        try
        {
            if (_gridLayer is not null) _gridLayer.IsVisible = false;
            SchematicCanvas.RenderTransform = null;

            var dpi = new Vector(96 * scale, 96 * scale);
            using var fullBitmap = new RenderTargetBitmap(
                new PixelSize((int)(renderW * scale), (int)(renderH * scale)), dpi);
            fullBitmap.Render(SchematicCanvas);

            using var cropped = new RenderTargetBitmap(
                new PixelSize((int)(outW * scale), (int)(outH * scale)), dpi);
            using (var ctx = cropped.CreateDrawingContext())
            {
                ctx.FillRectangle(Brush(_darkTheme ? "#1E2127" : "#FFFFFF"), new Rect(0, 0, outW, outH));
                // sourceRect — в пикселях исходного битмапа, destRect — в DIP целевого
                ctx.DrawImage(
                    fullBitmap,
                    new Rect(minX * scale, minY * scale, outW * scale, outH * scale),
                    new Rect(0, 0, outW, outH));
            }

            cropped.Save(path);
            StatusText.Text = L("Export_Png_Success", System.IO.Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            StatusText.Text = L("Export_Png_Error", ex.Message);
        }
        finally
        {
            if (_gridLayer is not null) _gridLayer.IsVisible = gridWasVisible;
            SchematicCanvas.RenderTransform = previousTransform;
            SchematicCanvas.InvalidateMeasure();
            SchematicCanvas.InvalidateArrange();
        }
    }

    private static bool IsDarkTime(DateTime time) => time.Hour >= 19 || time.Hour < 7;

    private void SetTheme(bool dark)
    {
        var btnBg = dark ? Brush("#2E3440") : Brushes.White;

        Resources["ToolBtnBg"] = btnBg;
        Resources["ToolBtnHoverBg"] = dark ? Brush("#3B4252") : Brush("#EFF6FF");
        Resources["ToolBtnBorder"] = dark ? Brush("#434C5E") : Brush("#CBD5E1");
        Resources["ToolBtnHoverBorder"] = Brush("#60A5FA");

        LeftToolbarBorder.Background = dark ? Brush("#252932") : Brushes.White;
        LeftToolbarBorder.BorderBrush = dark ? Brush("#353B48") : Brush("#D6DEE9");

        _darkTheme = dark;
        if (Application.Current is { } app) app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Background = dark ? Brush("#181A1F") : Brush("#F3F6FA");
        ThemeIconText.Text = dark ? "☼" : "☾";
        ComponentLibraryBorder.Background = dark ? Brush("#252932") : Brushes.White;
        ComponentLibraryBorder.BorderBrush = dark ? Brush("#353B48") : Brush("#D6DEE9");
        LibraryTitleText.Foreground = dark ? Brush("#F8FAFC") : Brush("#1E293B");
        UpdateCollapsedLibraryText();
        ComponentSearchBox.Classes.Set("lightSearch", !dark);
        if (CollapseLibraryIcon is not null)
            CollapseLibraryIcon.Foreground = dark ? Brush("#94A3B8") : Brush("#64748B");
        if (ExpandLibraryIcon is not null)
            ExpandLibraryIcon.Foreground = dark ? Brush("#94A3B8") : Brush("#64748B");
        UpdateLibraryToggleUi();
        RebuildComponentLibrary();
        ThemeIconText.Foreground = dark ? Brush("#FBBF24") : Brush("#64748B");
        ThemeToggleButton.Background = dark ? Brush("#2E3440") : Brushes.White;
        ThemeToggleButton.BorderBrush = dark ? Brush("#434C5E") : Brush("#DCE4EF");
        TopBar.Background = dark ? Brush("#252932") : Brushes.White;
        TopBar.BorderBrush = dark ? Brush("#353B48") : Brush("#D9E1EC");
        FileMenuButton.Foreground = dark ? Brushes.White : Brush("#172033");
        LanguageButton.Background = dark ? Brush("#2E3440") : Brushes.White;
        LanguageButton.Foreground = dark ? Brushes.White : Brush("#334155");
        LanguageButton.BorderBrush = dark ? Brush("#434C5E") : Brush("#DCE4EF");
        ViewportBorder.Background = dark ? Brush("#1E2127") : Brushes.White;
        ViewportBorder.BorderBrush = dark ? Brush("#353B48") : Brush("#D6DEE9");
        StatusBar.Background = dark ? Brush("#252932") : Brushes.White;
        StatusBar.BorderBrush = dark ? Brush("#353B48") : Brush("#D9E1EC");
        StatusText.Foreground = dark ? Brush("#CBD5E1") : Brush("#64748B");
        if (SelectedPropsBar is not null)
        {
            SelectedPropsBar.Background = dark ? Brush("#EE1E242E") : Brush("#EEFFFFFF");
            SelectedPropsBar.BorderBrush = dark ? Brush("#3B82F6") : Brush("#CBD5E1");
            PropKindText.Foreground = dark ? Brush("#94A3B8") : Brush("#64748B");
        }
        if (SimIndicatorText is not null)
        {
            if (_simulator.IsRunning)
                SimIndicatorText.Foreground = dark ? Brush("#4ADE80") : Brush("#16A34A");
            else
                SimIndicatorText.Foreground = Brush("#94A3B8");
        }
        SchematicCanvas.Background = dark ? Brush("#1E2127") : Brushes.White;
        Viewport.Background = dark ? Brush("#1E2127") : Brushes.White;
        var toolFg = dark ? Brush("#E2E8F0") : Brush("#334155");
        if (ToggleToolbarIcon is not null)
            ToggleToolbarIcon.Foreground = dark ? Brush("#94A3B8") : Brush("#64748B");
        if (DockSideIcon is not null)
            DockSideIcon.Foreground = dark ? Brush("#E2E8F0") : Brush("#64748B");
        TextToolButton.Foreground = toolFg;
        RectToolButton.Foreground = toolFg;
        CircleToolButton.Foreground = toolFg;
        LineToolButton.Foreground = toolFg;
        UndoToolbarButton.Foreground = toolFg;
        RotateToolbarButton.Foreground = toolFg;
        DeleteToolbarButton.Foreground = toolFg;
        ZoomInButton.Foreground = toolFg;
        ZoomOutButton.Foreground = toolFg;
        UpdateHandToolAppearance();
        NewTabButton.Foreground = dark ? Brush("#CBD5E1") : Brush("#64748B");
        if (this.FindControl<Border>("TabsBarBorder") is { } tabsBar)
        {
            tabsBar.Background = dark ? Brush("#20242C") : Brush("#F8FAFC");
            tabsBar.BorderBrush = dark ? Brush("#353B48") : Brush("#E2E8F0");
        }
        RebuildTabs();
        _simComponentCache.Clear();
        _simWireCache.Clear();
        _gridCount = -1;
        Redraw();
    }

    private void ThemeToggle_Click(object? sender, RoutedEventArgs e) => SetTheme(!_darkTheme);

    private static string L(string key, params object[] args) => LocalizationService.Get(key, args);

    private static string LocalizedPaletteTitle(string title)
    {
        var key = title switch
        {
            "Автомат Unifilar" => "Comp_BreakerUnifilar",
            "Звонок" => "Comp_Bell",
            "Сирена" => "Comp_Siren",
            "Предохранитель" => "Comp_Fuse",
            "Контакт таймера вкл. NO" => "Comp_TimerOnContactNO",
            "Контакт таймера вкл. NC" => "Comp_TimerOnContactNC",
            "Контакт таймера выкл. NO" => "Comp_TimerOffContactNO",
            "Контакт таймера выкл. NC" => "Comp_TimerOffContactNC",
            "Контакт таймера вкл/выкл" => "Comp_TimerOnOffContactNO_NC",
            "Таймер задержки включения" => "Comp_TimerOnDelay",
            "Таймер задержки выключения" => "Comp_TimerOffDelay",
            "Таймер вкл/выкл" => "Comp_TimerOnOffDelay",
            "Crossover switch" => "Comp_CrossoverSwitch",
            "Кнопка NO" => "Comp_PushButtonNO", "Кнопка NC" => "Comp_PushButtonNC",
            "Кнопка NO+NC" => "Comp_PushButtonNO_NC", "Кнопка CON" => "Comp_PushButtonCon",
            "Переключатель NO" => "Comp_ToggleSwitchNO", "Переключатель NC" => "Comp_ToggleSwitchNC",
            "Переключатель NO+NC" => "Comp_ToggleSwitchNO_NC", "Переключатель CON" => "Comp_ToggleSwitchCon",
            "Контакт NO" => "Comp_AuxContactNO", "Контакт NC" => "Comp_AuxContactNC",
            "Контакт NO+NC" => "Comp_AuxContactNO_NC", "CON contact" => "Comp_ConContact",
            "Концевик NO" => "Comp_LimitSwitchNO", "Концевик NC" => "Comp_LimitSwitchNC",
            "Термореле NO (97-98)" => "Comp_OverloadNO", "Термореле NC (95-96)" => "Comp_ThermalRelayAuxNC",
            "Термореле NC+NO (95-96/97-98)" => "Comp_ThermalRelayAuxNO_NC",
            "Контактор 2-полюсный" => "Comp_Contactor2P", "Контактор 3-полюсный" => "Comp_Contactor3P",
            "Контактор 4-полюсный" => "Comp_Contactor4P", "Катушка" => "Comp_Coil", "Тепловая защита" => "Comp_OverloadNC",
            "Автомат 1P" => "Comp_Breaker1P", "Автомат 1P+N" => "Comp_Breaker1PN", "Автомат 2P" => "Comp_Breaker2P",
            "Автомат 3P" => "Comp_Breaker3P", "Автомат 3P+N" => "Comp_Breaker3PN", "УЗО 1P+N" => "Comp_Rcd1PN",
            "УЗО 3P+N" => "Comp_Rcd3PN", "Тепловое реле" => "Comp_ThermalRelay",
            "Фаза" => "Comp_PowerPhase", "Нейтраль" => "Comp_PowerNeutral", "Земля" => "Comp_PowerEarth",
            "Фаза и нейтраль" => "Comp_PowerPhaseNeutral", "Фаза, нейтраль и земля" => "Comp_PowerPhaseNeutralEarth",
            "Три фазы" => "Comp_PowerThreePhase", "Три фазы и земля" => "Comp_PowerThreePhaseEarth",
            "Три фазы и нейтраль" => "Comp_PowerThreePhaseNeutral", "Три фазы, нейтраль и земля" => "Comp_PowerThreePhaseNeutralEarth",
            "Плюс DC" => "Comp_PowerPlus", "Минус DC" => "Comp_PowerMinus", "Земля DC" => "Comp_PowerDcEarth",
            "Лампа" => "Comp_Lamp", "Лампа мигающая" => "Comp_BlinkingLamp", "Двигатель AC 3~" => "Comp_AcMotor",
            "Двигатель AC 3~ (Y/Δ)" => "Comp_AcMotorStarDelta", "Двигатель AC 1~" => "Comp_AcMotor1P", "Двигатель DC" => "Comp_DcMotor",
            _ => ""
        };
        return string.IsNullOrEmpty(key) ? title : LocalizationService.Get(key);
    }

    private void ApplyLanguage()
    {
        FileMenuButton.Content = L("Menu_File");
        LanguageButton.Content = LocalizationService.CurrentLanguage switch
        {
            AppLanguage.Ru => "RU",
            AppLanguage.En => "EN",
            _ => "ES"
        };
        ToolTip.SetTip(HandToolButton, L("Tool_Hand"));
        ToolTip.SetTip(ZoomInButton, L("Tool_ZoomIn"));
        ToolTip.SetTip(ZoomOutButton, L("Tool_ZoomOut"));
        ToolTip.SetTip(FitViewButton, L("Tool_Fit"));
        ToolTip.SetTip(ThemeToggleButton, L("Menu_Theme"));
        ToolTip.SetTip(UndoToolbarButton, L("Tool_Undo"));
        ToolTip.SetTip(RotateToolbarButton, L("Tool_Rotate"));
        ToolTip.SetTip(DeleteToolbarButton, L("Tool_Delete"));
        ToolTip.SetTip(WireColorToolbarButton, L("Tool_WireColor"));
        ToolTip.SetTip(TextToolButton, L("Tool_Text"));
        ToolTip.SetTip(RectToolButton, L("Tool_Rect"));
        ToolTip.SetTip(CircleToolButton, L("Tool_Circle"));
        ToolTip.SetTip(LineToolButton, L("Tool_Line"));
        ToolTip.SetTip(NewTabButton, L("Tab_New"));
        LibraryTitleText.Text = L("Library_Title");
        UpdateCollapsedLibraryText();
        ComponentSearchBox.Watermark = L("Library_Search_Watermark");
        UpdateLibraryToggleUi();
        RebuildComponentLibrary();
        SimIndicatorText.Text = L(_simulator.IsRunning ? "Sim_Badge_Running" : "Sim_Badge_Stopped");
        ToolTip.SetTip(LanguageButton, L("Menu_Language"));

        var categoryKeys = new[] { "Cat_Power", "Cat_Breakers", "Cat_Contactors", "Cat_Motors", "Cat_Buttons", "Cat_Coils", "Cat_Relays" };

        if (RunButtonText is not null) RunButtonText.Text = L("Run");
        if (StopButtonText is not null) StopButtonText.Text = L("Stop");
        ToolTip.SetTip(RunButton, L("Run"));
        ToolTip.SetTip(StopButton, L("Stop"));

        if (_simulator.IsRunning)
        {
            _simulator.RefreshLocalization(_project);
            if (_selected is not null)
                StatusText.Text = $"{_selected.Tag}: {_simulator.GetState(_selected.Id)}";
            else
                StatusText.Text = _simulator.Message;
        }
        else if (_selected is not null)
        {
            RefreshSelectedStatus();
        }
        else
        {
            StatusText.Text = _showingZoomStatus
                ? $"{L("Zoom_Status")} {Math.Round(_zoom * 100)}%."
                : L("Ready_Status");
        }
    }

    private bool _showingZoomStatus = false;

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        await SaveProjectAsync();
    }


    private async Task<bool> SaveProjectAsync()
    {
        var path = _currentFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L("Save_Dialog_Title"),
                SuggestedFileName = _project.Name,
                DefaultExtension = "cforge",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("CircuitForge project (*.cforge)") { Patterns = new[] { "*.cforge" } },
                    new FilePickerFileType("JSON (*.json)") { Patterns = new[] { "*.json" } }
                }
            });
            path = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (string.IsNullOrEmpty(System.IO.Path.GetExtension(path))) path += ".cforge";
        }
        _files.Save(path, _project);
        _currentFilePath = path;
        if (_activeTab is not null)
        {
            _activeTab.FilePath = path;
            _activeTab.IsDirty = false;
        }
        RebuildTabs();  
        SaveCameraState();
        StatusText.Text = L("Saved_Status", System.IO.Path.GetFileName(path));
        return true;
    }
    private void CenterProjectOnCanvas(ProjectDocument doc)
    {
        if (doc.Components.Count == 0) return;

        var minX = doc.Components.Min(c => c.X);
        var maxX = doc.Components.Max(c => c.X);
        var minY = doc.Components.Min(c => c.Y);
        var maxY = doc.Components.Max(c => c.Y);

        var canvasWidth = double.IsNaN(SchematicCanvas.Width) ? 3000.0 : SchematicCanvas.Width;
        var canvasHeight = double.IsNaN(SchematicCanvas.Height) ? 2000.0 : SchematicCanvas.Height;

        var dx = Snap(canvasWidth / 2.0 - (minX + maxX) / 2.0);
        var dy = Snap(canvasHeight / 2.0 - (minY + maxY) / 2.0);

        foreach (var c in doc.Components)
        {
            c.X += dx;
            c.Y += dy;
        }

        foreach (var w in doc.Wires)
        {
            if (w.Waypoints is null) continue;
            foreach (var wp in w.Waypoints)
            {
                wp.X += dx;
                wp.Y += dy;
            }
        }
    }

    private async void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (_simulator.IsRunning) { StatusText.Text = L("Sim_Stop_Before_Open"); return; }
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L("Open_Dialog_Title"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("CircuitForge / CADe SIMU (*.cforge;*.json;*.cad)") { Patterns = new[] { "*.cforge", "*.json", "*.cad" } },
                FilePickerFileTypes.All
            }
        });
        var fileName = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(fileName)) return;
        try
        {
            SaveCameraState();
            var isCadSimu = IsCadSimuFile(fileName);
            var fullPath = System.IO.Path.GetFullPath(fileName);

            // Если этот файл уже открыт в одной из вкладок — просто переключаемся на неё
            if (!isCadSimu)
            {
                var existing = _tabs.FirstOrDefault(t =>
                    !string.IsNullOrWhiteSpace(t.FilePath) &&
                    string.Equals(System.IO.Path.GetFullPath(t.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    SwitchToTab(existing);
                    return;
                }
            }

            ProjectDocument loadedProject;
            string[] unsupportedCadParts = Array.Empty<string>();
            if (isCadSimu)
            {
                var imported = _cadImporter.Import(fileName);
                loadedProject = imported.Project;
                CenterProjectOnCanvas(loadedProject);
                unsupportedCadParts = imported.UnsupportedComponents.ToArray();
            }
            else loadedProject = _files.Load(fileName);

            foreach (var wire in loadedProject.Wires)
                if (string.IsNullOrWhiteSpace(wire.ColorKey) || !WireColors.Any(c => c.Key == wire.ColorKey)) wire.ColorKey = "Brown";

            var openedPath = isCadSimu ? null : fileName;

            // Если текущая вкладка без имени ещё пустая — открываем файл прямо в ней.
            // Иначе — открываем файл в новой вкладке справа.
            if (_activeTab is { FilePath: null } emptyTab &&
                _project.Components.Count == 0 && _project.Wires.Count == 0)
            {
                emptyTab.Project = loadedProject;
                emptyTab.FilePath = openedPath;
                emptyTab.IsDirty = false;
                emptyTab.UndoStack.Clear();
                emptyTab.CameraInitialized = false;
                _activeTab = null;
                SwitchToTab(emptyTab);
            }
            else
            {
                var newTab = new ProjectTab
                {
                    Project = loadedProject,
                    FilePath = openedPath
                };
                _tabs.Add(newTab);
                SwitchToTab(newTab);
            }

            string fileNameOnly = System.IO.Path.GetFileName(fileName);
            if (isCadSimu && _activeTab is not null)
            {
                PopulateCadImportUnconnectedTerminals(_activeTab);
                if (_activeTab.CadImportUnconnectedTerminals.Count > 0)
                {
                    _activeTab.ImportWarningShownUtc = DateTime.UtcNow;
                    _importWarningTimer.Start();
                }
                else
                {
                    _activeTab.ImportWarningShownUtc = null;
                    _importWarningTimer.Stop();
                }
                Redraw();
            }

            StatusText.Text = isCadSimu
                ? (_activeTab is { CadImportUnconnectedTerminals.Count: > 0 }
                    ? L("Import_Cad_Unconnected", fileNameOnly, _activeTab.CadImportUnconnectedTerminals.Count)
                    : $"{LocalizationService.Get("ImportedFromCadSimu")}: {fileNameOnly}")
                : $"{LocalizationService.Get("Opened")}: {fileNameOnly}";

            if (unsupportedCadParts.Length > 0)
            {
                var listed = string.Join(Environment.NewLine, unsupportedCadParts.Take(12));
                var suffix = unsupportedCadParts.Length > 12 ? L("Unsupported_More", unsupportedCadParts.Length - 12) : "";
                await ShowMessageAsync(L("Unsupported_Title"), L("Unsupported_Body", listed + suffix));
            }
        }
        catch (Exception ex)
        {
            await ShowMessageAsync(L("Open_Error_Title"), L("Open_Error_Body", ex.Message));
        }
    }
    private static bool IsCadSimuFile(string path)
    {
        using var reader = new System.IO.StreamReader(path);
        return reader.ReadLine()?.StartsWith("CADe_SIMU*", StringComparison.OrdinalIgnoreCase) == true;
    }
}

public readonly record struct TerminalRef(Guid ComponentId, string TerminalId);
public sealed record CameraState(double Zoom, double X, double Y);
public sealed record PaletteItem(string Title, ComponentKind? Kind, string DefaultTag, bool IsWire = false);
