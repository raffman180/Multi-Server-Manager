using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace Esm.Mobile;

[Activity(Label = "Multi Server Manager", MainLauncher = true, Exported = true, Theme = "@style/AppTheme",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize |
                           ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Density,
    WindowSoftInputMode = SoftInput.AdjustResize)]
public sealed class MainActivity : Activity
{
    FrameLayout _host = null!;
    readonly List<Screen> _stack = [];
    bool _visible;

    internal Session? Session { get; set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Ui.Ctx = this;
        // draw behind the system bars on every Android version, then keep the content clear of them (see InsetPadding)
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) Window!.SetDecorFitsSystemWindows(false);
        else
        {
#pragma warning disable CA1422, CS0618
            Window!.DecorView.SystemUiVisibility = (StatusBarVisibility)(SystemUiFlags.LayoutStable | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation);
#pragma warning restore CA1422, CS0618
        }
#pragma warning disable CA1422, CS0618
        Window.SetStatusBarColor(Android.Graphics.Color.Transparent);
        Window.SetNavigationBarColor(Android.Graphics.Color.Transparent);
#pragma warning restore CA1422, CS0618
        _host = new FrameLayout(this);
        _host.SetBackgroundColor(Pal.Bg);
        _host.SetOnApplyWindowInsetsListener(new InsetPadding());
        SetContentView(_host);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, new BackCallback(this));
        Show(new ConnectScreen(this, autoConnect: true), replace: true);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _visible = true;
        if (Session is { Closed: true } || (Session is null && _stack.Count > 0 && _stack[^1] is not ConnectScreen))
        {
            Show(new ConnectScreen(this, autoConnect: true), replace: true);
            Session?.Dispose();
            Session = null;
            return;
        }
        if (_stack.Count > 0) _stack[^1].Shown();
    }

    protected override void OnPause()
    {
        _visible = false;
        if (_stack.Count > 0) _stack[^1].Hidden();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        Session?.Dispose();
        base.OnDestroy();
    }

    internal void Show(Screen screen, bool replace = false)
    {
        if (_stack.Count > 0)
        {
            var top = _stack[^1];
            top.Hidden();
            _host.RemoveAllViews();
            if (replace) _stack.Clear();
        }
        _stack.Add(screen);
        screen.View ??= screen.Build();
        _host.AddView(screen.View, new FrameLayout.LayoutParams(Ui.Match, Ui.Match));
        if (_visible) screen.Shown();
    }

    internal void Back()
    {
        if (_stack.Count == 0) { Finish(); return; }
        var top = _stack[^1];
        if (top.HandleBack()) return;
        if (_stack.Count == 1) { Finish(); return; }
        top.Hidden();
        _stack.RemoveAt(_stack.Count - 1);
        _host.RemoveAllViews();
        var below = _stack[^1];
        below.View ??= below.Build();
        _host.AddView(below.View, new FrameLayout.LayoutParams(Ui.Match, Ui.Match));
        below.Shown();
    }

    /// <summary>Uses a new connection; when it drops, the app goes back to the connect screen and tries again.</summary>
    internal void Attach(Session session)
    {
        Session?.Dispose();
        Session = session;
        session.Changed += what =>
        {
            if (what == "closed" && Session == session) Lost();
        };
        if (session.Closed) RunOnUiThread(Lost);

        void Lost()
        {
            if (Session != session) return;
            Ui.Toast(Tr.T("Verbindung zum Server-PC getrennt. Verbinde neu …", "Connection to the server PC lost. Reconnecting …"));
            // the screen being left still unsubscribes from the session, so drop it only afterwards
            Show(new ConnectScreen(this, autoConnect: true), replace: true);
            Session = null;
            session.Dispose();
        }
    }

    /// <summary>Back to the connect screen, e.g. after "Disconnect".</summary>
    internal void Disconnect(bool forgetKey)
    {
        if (forgetKey) Prefs.Forget();
        Show(new ConnectScreen(this, autoConnect: false), replace: true);
        Session?.Dispose();
        Session = null;
    }

#pragma warning disable CS0672, CA1422
    public override void OnBackPressed() => Back();
#pragma warning restore CS0672, CA1422

    sealed class BackCallback(MainActivity a) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() => a.Back();
    }

    /// <summary>Keeps the content clear of the status bar, the navigation bar and the keyboard (edge-to-edge on Android 15+).</summary>
    sealed class InsetPadding : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.Ime() | WindowInsets.Type.DisplayCutout());
                v.SetPadding(i.Left, i.Top, i.Right, i.Bottom);
            }
            else
            {
#pragma warning disable CA1422
                v.SetPadding(insets.SystemWindowInsetLeft, insets.SystemWindowInsetTop, insets.SystemWindowInsetRight, insets.SystemWindowInsetBottom);
#pragma warning restore CA1422
            }
            return insets;
        }
    }
}

/// <summary>One full screen (connect, server list, one server).</summary>
abstract class Screen(MainActivity activity)
{
    protected MainActivity A { get; } = activity;
    protected Session S => A.Session!;

    /// <summary>False once the connection is gone: late answers must not touch the screen any more.</summary>
    protected bool Live => View is not null && A.Session is { Closed: false };
    public View? View { get; set; }
    CancellationTokenSource? _loops;

    public abstract View Build();

    /// <summary>Became visible: start listening and polling.</summary>
    public virtual void Shown() { }

    /// <summary>Hidden or app in the background: stop everything that runs.</summary>
    public virtual void Hidden() => StopLoops();

    /// <summary>True when the screen handled the back key itself.</summary>
    public virtual bool HandleBack() => false;

    /// <summary>Runs work now and then every few milliseconds on the UI thread until the screen is hidden.</summary>
    protected void Every(int ms, Func<Task> work)
    {
        _loops ??= new CancellationTokenSource();
        var token = _loops.Token;
        _ = Loop();
        async Task Loop()
        {
            while (!token.IsCancellationRequested)
            {
                try { await work(); } catch { /* the next round tries again; errors show where the work reports them */ }
                try { await Task.Delay(ms, token); } catch (System.OperationCanceledException) { return; }
            }
        }
    }

    protected void StopLoops()
    {
        _loops?.Cancel();
        _loops = null;
    }

    /// <summary>Top bar with a back arrow, a title and an optional line below.</summary>
    protected LinearLayout Header(string title, string? subtitle, bool back, out TextView titleView, out TextView subtitleView, View? action = null)
    {
        var bar = Ui.Row();
        bar.SetPadding(Ui.Dp(back ? 6 : 20), Ui.Dp(10), Ui.Dp(12), Ui.Dp(6));
        if (back)
        {
            var arrow = Ui.Button("‹", A.Back, Ui.Kind.Flat);
            arrow.SetTextSize(Android.Util.ComplexUnitType.Sp, 28);
            arrow.SetTextColor(Pal.Text);
            arrow.SetPadding(Ui.Dp(10), 0, Ui.Dp(10), Ui.Dp(4));
            bar.AddView(arrow, Ui.Lp(Ui.Wrap, Ui.Wrap));
        }
        var texts = Ui.Column();
        titleView = Ui.Text(title, 21, Pal.Text, true);
        titleView.SetSingleLine(true);
        titleView.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        texts.AddView(titleView);
        subtitleView = Ui.Muted(subtitle ?? "", 13);
        subtitleView.Visibility = string.IsNullOrEmpty(subtitle) ? ViewStates.Gone : ViewStates.Visible;
        texts.AddView(subtitleView);
        bar.AddView(texts, Ui.Lp(0, Ui.Wrap, 1));
        if (action is not null) bar.AddView(action, Ui.Lp(Ui.Wrap, Ui.Wrap));
        return bar;
    }
}
