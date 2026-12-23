namespace DockHub.Core.Settings;

// The values of config.json's settings, spelled as DockHub 1.x and DockHub for Mac write them.

public enum DockEdge { Bottom, Top, Left, Right }

/// <summary>Replace: DockHub hides the Windows taskbar. ShowBoth: both stay.</summary>
public enum TaskbarMode { Replace, ShowBoth }

/// <summary>Auto: dark from sunset to sunrise, or between set times.</summary>
public enum ThemePreference { Dark, Light, System, Auto }

/// <summary>1.x's cards on the desktop: glass, solid, or none (the widget straight on the wallpaper).</summary>
public enum DesktopWidgetLook { Glass, Solid, Clear }

/// <summary>1.x's glass: Blur (DWM blur), Acrylic, Solid (no blur), Transparent (a tint over the plain desktop).</summary>
public enum BackdropKind { Blur, Acrylic, Solid, Transparent }

public enum DockSize { Small, Medium, Large }

public enum MotionPreference { System, Full, Reduced, Off }

public enum DockLayout { Floating, Attached }

public enum DockWidthMode { Full, Fit }

public enum DockAlignment { Start, Center }

public enum DockItemKind { App, Widget, Separator, Group }

public enum UiLanguage { System, English, Turkish, German, Spanish }

public enum RunningIndicatorStyle { Line, Dots, Off }

/// <summary>1.x's "Combine app buttons": one per app, or one per window.</summary>
public enum CombineButtons { Always, Never }
