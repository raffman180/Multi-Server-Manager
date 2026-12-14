using System.Globalization;
using System.Text.Json.Nodes;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Widget;

namespace Esm.Mobile;

/// <summary>German on German phones, English everywhere else.</summary>
static class Tr
{
    public static readonly bool De = (Java.Util.Locale.Default?.Language ?? "").StartsWith("de", StringComparison.OrdinalIgnoreCase);
    public static string T(string de, string en) => De ? de : en;
}

static class AppInfo
{
    public const string Version = "1.0.0";
    public static string DeviceName => $"{Tr.T("Handy", "Phone")} ({Android.OS.Build.Model ?? "Android"})";
}

/// <summary>Address and key of the last manager, kept only on this phone.</summary>
static class Prefs
{
    static ISharedPreferences P => Android.App.Application.Context.GetSharedPreferences("connection", FileCreationMode.Private)!;
    public static string Address => P.GetString("address", "") ?? "";
    public static string Key => P.GetString("key", "") ?? "";
    public static void Save(string address, string key)
    {
        using var e = P.Edit()!;
        e.PutString("address", address);
        e.PutString("key", key);
        e.Apply();
    }
    public static void Forget()
    {
        using var e = P.Edit()!;
        e.Remove("key");
        e.Apply();
    }
}

/// <summary>Reading values the manager sends.</summary>
static class J
{
    public static string Str(JsonNode? n, string fallback = "")
    {
        if (n is not JsonValue v) return fallback;
        return v.TryGetValue<string>(out var s) ? s : v.ToJsonString();
    }

    public static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        return v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : null;
    }

    public static bool Bool(JsonNode? n, bool fallback = false)
    {
        if (n is not JsonValue v) return fallback;
        if (v.TryGetValue<bool>(out var b)) return b;
        return v.TryGetValue<string>(out var s) && bool.TryParse(s, out b) ? b : fallback;
    }

    public static DateTime? Time(JsonNode? n)
    {
        if (n is JsonValue v && v.TryGetValue<DateTime>(out var t)) return t.ToLocalTime();
        return DateTimeOffset.TryParse(Str(n), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var o) ? o.LocalDateTime : null;
    }

    public static List<JsonObject> Objects(JsonNode? n) =>
        n is JsonArray a ? a.OfType<JsonObject>().Select(o => (JsonObject)o.DeepClone()).ToList() : [];

    public static string Number(double d) => d.ToString("0.##", CultureInfo.CurrentCulture);

    /// <summary>"2 / 6" for a running profile that reports players; null when the game has no player info or it is still unknown.</summary>
    public static string? ProfilePlayers(JsonObject p)
    {
        if (!Bool(p["running"]) || !Bool(p["showsPlayers"]) || Num(p["players"]) is not { } count) return null;
        return Num(p["maxPlayers"]) is { } max ? $"{count:0} / {max:0}" : $"{count:0}";
    }

    public static string Uptime(DateTime? since)
    {
        if (since is not { } s) return "—";
        var span = DateTime.Now - s;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalDays >= 1 ? $"{(int)span.TotalDays} d {span:hh\\:mm\\:ss}" : span.ToString(@"hh\:mm\:ss");
    }

    public static string Bytes(double bytes) => bytes >= 1024d * 1024 * 1024
        ? $"{bytes / (1024d * 1024 * 1024):0.0} GB"
        : $"{bytes / (1024d * 1024):0} MB";
}

/// <summary>The "Flammenaltar" colours of the Windows manager.</summary>
static class Pal
{
    public static readonly Color Bg = Color.ParseColor("#161414");
    public static readonly Color Surface = Color.ParseColor("#221E1C");
    public static readonly Color Raised = Color.ParseColor("#2E2926");
    public static readonly Color Line = Color.ParseColor("#3D3531");
    public static readonly Color Text = Color.ParseColor("#ECE6DA");
    public static readonly Color Muted = Color.ParseColor("#A89C92");
    public static readonly Color Ash = Color.ParseColor("#6E6560");
    public static readonly Color Ember = Color.ParseColor("#E8772E");
    public static readonly Color Flame = Color.ParseColor("#F2C14E");
    public static readonly Color Bad = Color.ParseColor("#E66A52");
    public static readonly Color OnEmber = Color.ParseColor("#1C120C");
    public static readonly Color Console = Color.ParseColor("#0E0C0B");

    public static Color ForState(string state, bool trouble = false) => trouble ? Bad : state switch
    {
        "Online" => Flame,
        "Starting" or "Stopping" or "Updating" => Ember,
        _ => Ash,
    };
}

static class Ui
{
    public static Context Ctx { get; set; } = null!;

    public static int Dp(float v) => (int)Math.Round(v * Ctx.Resources!.DisplayMetrics!.Density);

    public static TextView Text(string text, float sp = 15, Color? color = null, bool bold = false)
    {
        var t = new TextView(Ctx) { Text = text };
        t.SetTextSize(ComplexUnitType.Sp, sp);
        t.SetTextColor(color ?? Pal.Text);
        t.SetLineSpacing(0, 1.12f);
        if (bold) t.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal), TypefaceStyle.Normal);
        return t;
    }

    public static TextView Muted(string text, float sp = 13.5f) => Text(text, sp, Pal.Muted);

    public static TextView Heading(string text)
    {
        var t = Text(text, 17, Pal.Text, true);
        t.SetPadding(0, Dp(22), 0, Dp(8));
        return t;
    }

    public static LinearLayout Column(int pad = 0)
    {
        var l = new LinearLayout(Ctx) { Orientation = Android.Widget.Orientation.Vertical };
        if (pad > 0) l.SetPadding(Dp(pad), Dp(pad), Dp(pad), Dp(pad));
        return l;
    }

    public static LinearLayout Row()
    {
        var l = new LinearLayout(Ctx) { Orientation = Android.Widget.Orientation.Horizontal };
        l.SetGravity(GravityFlags.CenterVertical);
        return l;
    }

    public static LinearLayout.LayoutParams Lp(int w = ViewGroup.LayoutParams.MatchParent, int h = ViewGroup.LayoutParams.WrapContent,
        float weight = 0, int top = 0, int bottom = 0, int left = 0, int right = 0)
    {
        var p = new LinearLayout.LayoutParams(w, h, weight);
        p.SetMargins(Dp(left), Dp(top), Dp(right), Dp(bottom));
        return p;
    }

    public const int Wrap = ViewGroup.LayoutParams.WrapContent;
    public const int Match = ViewGroup.LayoutParams.MatchParent;

    public static GradientDrawable Round(Color fill, float radius = 14, Color? stroke = null)
    {
        var g = new GradientDrawable();
        g.SetColor(fill);
        g.SetCornerRadius(Dp(radius));
        if (stroke is { } s) g.SetStroke(Dp(1), s);
        return g;
    }

    public static LinearLayout Card(int padH = 16, int padV = 14)
    {
        var c = Column();
        c.Background = Round(Pal.Surface, 16);
        c.SetPadding(Dp(padH), Dp(padV), Dp(padH), Dp(padV));
        return c;
    }

    public static Drawable Pressable(Color fill, float radius = 12) =>
        new RippleDrawable(ColorStateList.ValueOf(Color.Argb(56, 255, 255, 255)), Round(fill, radius), Round(Color.White, radius));

    public enum Kind { Primary, Quiet, Danger, Flat }

    public static Button Button(string text, Action onClick, Kind kind = Kind.Quiet)
    {
        var b = new Button(Ctx) { Text = text };
        b.SetAllCaps(false);
        b.SetTextSize(ComplexUnitType.Sp, 15);
        b.SetMinHeight(Dp(46));
        b.SetMinimumHeight(Dp(46));
        b.StateListAnimator = null;
        b.SetPadding(Dp(16), Dp(8), Dp(16), Dp(8));
        var (fill, fg) = kind switch
        {
            Kind.Primary => (Pal.Ember, Pal.OnEmber),
            Kind.Danger => (Color.ParseColor("#3A2420"), Pal.Bad),
            Kind.Flat => (Color.Transparent, Pal.Ember),
            _ => (Pal.Raised, Pal.Text),
        };
        b.Background = Pressable(fill);
        b.SetTextColor(fg);
        if (kind == Kind.Primary) b.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal), TypefaceStyle.Normal);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static void Enable(View v, bool on)
    {
        v.Enabled = on;
        v.Alpha = on ? 1f : 0.38f;
    }

    public static EditText Input(string hint, string text = "", bool secret = false, bool number = false, bool code = false)
    {
        var e = new EditText(Ctx) { Hint = hint, Text = text };
        e.SetTextColor(Pal.Text);
        e.SetHintTextColor(Pal.Ash);
        e.SetTextSize(ComplexUnitType.Sp, 16);
        e.SetSingleLine(true);
        e.InputType = secret ? InputTypes.ClassText | InputTypes.TextVariationPassword
            : number ? InputTypes.ClassNumber | InputTypes.NumberFlagDecimal | InputTypes.NumberFlagSigned
            : code ? InputTypes.ClassText | InputTypes.TextVariationVisiblePassword | InputTypes.TextFlagNoSuggestions
            : InputTypes.ClassText | InputTypes.TextFlagCapSentences;
        e.Background = Round(Pal.Raised, 12, Pal.Line);
        e.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
        return e;
    }

    /// <summary>An input with a show/hide button for secrets.</summary>
    public static LinearLayout SecretInput(EditText input)
    {
        var row = Row();
        row.AddView(input, Lp(0, Wrap, 1));
        var shown = false;
        Button? toggle = null;
        toggle = Button(Tr.T("Zeigen", "Show"), () =>
        {
            shown = !shown;
            var at = input.SelectionEnd;
            input.InputType = shown ? InputTypes.ClassText | InputTypes.TextVariationVisiblePassword | InputTypes.TextFlagNoSuggestions
                                    : InputTypes.ClassText | InputTypes.TextVariationPassword;
            input.SetSelection(Math.Max(0, Math.Min(at, input.Text?.Length ?? 0)));
            toggle!.Text = shown ? Tr.T("Verbergen", "Hide") : Tr.T("Zeigen", "Show");
        }, Kind.Flat);
        row.AddView(toggle, Lp(Wrap, Wrap, left: 4));
        return row;
    }

    public static ScrollView Scroll(View content, int padH = 20, int padTop = 16, int padBottom = 28)
    {
        var s = new ScrollView(Ctx) { FillViewport = true };
        content.SetPadding(Dp(padH), Dp(padTop), Dp(padH), Dp(padBottom));
        s.AddView(content, new ViewGroup.LayoutParams(Match, Wrap));
        return s;
    }

    /// <summary>A small coloured dot for the server state.</summary>
    public static View Dot(Color color, float size = 10)
    {
        var v = new View(Ctx);
        var g = new GradientDrawable();
        g.SetShape(ShapeType.Oval);
        g.SetColor(color);
        v.Background = g;
        v.LayoutParameters = new LinearLayout.LayoutParams(Dp(size), Dp(size));
        return v;
    }

    public static void Toast(string text) =>
        Android.Widget.Toast.MakeText(Ctx, text, ToastLength.Long)?.Show();

    public static Task<bool> ConfirmAsync(string title, string message, string yes, bool danger = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        var dialog = new Android.App.AlertDialog.Builder(Ctx)
            .SetTitle(title)!
            .SetMessage(message)!
            .SetPositiveButton(yes, (_, _) => tcs.TrySetResult(true))!
            .SetNegativeButton(Tr.T("Abbrechen", "Cancel"), (_, _) => tcs.TrySetResult(false))!
            .SetCancelable(true)!
            .Create()!;
        dialog.DismissEvent += (_, _) => tcs.TrySetResult(false);
        dialog.Show();
        if (danger) dialog.GetButton((int)DialogButtonType.Positive)?.SetTextColor(Pal.Bad);
        return tcs.Task;
    }

    public static string StateText(string state) => state switch
    {
        "Online" => Tr.T("Online", "Online"),
        "Starting" => Tr.T("Startet …", "Starting …"),
        "Stopping" => Tr.T("Stoppt …", "Stopping …"),
        "Updating" => Tr.T("Aktualisiert …", "Updating …"),
        _ => Tr.T("Aus", "Off"),
    };

    /// <summary>A readable message for a failed request.</summary>
    public static string Error(Exception e) => e switch
    {
        Esm.Core.Remote.RemoteRequestException r => r.Message,
        TimeoutException => Tr.T("Der Server-PC hat nicht rechtzeitig geantwortet.", "The server PC did not answer in time."),
        IOException or ObjectDisposedException => Tr.T("Die Verbindung ist getrennt.", "The connection was lost."),
        _ => e.Message,
    };
}
