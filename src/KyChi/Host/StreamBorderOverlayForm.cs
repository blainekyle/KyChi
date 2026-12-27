using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace KyChi.Host;

public enum OverlayBorderStyle
{
    NavigatingBlue,
    SuccessEmerald,
    HandoffAmber
}

/// <summary>
/// True 32-bit per-pixel alpha-layered (UpdateLayeredWindow) autolauncher HUD that:
/// 1) Remains strictly non-activating and click-through (WS_EX_NOACTIVATE | WS_EX_TRANSPARENT) so
///    chiaki-ng NEVER loses foreground focus or controller responsiveness.
/// 2) Renders a 6-frame animated tiny robot operating a large PS5 DualSense controller (or loads
///    user-supplied PNG frames from wwwroot/assets/robot/frame_1.png..frame_6.png if present).
/// 3) Excludes itself from desktop screen capture via SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)
///    so CopyFromScreen / WinRT OCR reads chiaki-ng cleanly right underneath the alpha overlay!
/// </summary>
public sealed class StreamBorderOverlayForm : Form
{
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private const int WsExNoActivate = 0x08000000;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x00000002;
    private const uint WdaExcludeFromCapture = 0x00000011;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Size
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref Win32Point pptDst,
        ref Win32Size psize,
        IntPtr hdcSrc,
        ref Win32Point pptSrc,
        uint crKey,
        ref BlendFunction pblend,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);

    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly Bitmap?[] _customFrames = new Bitmap?[6];
    private readonly bool _hasCustomFrames;

    private Rectangle _targetBounds;
    private OverlayBorderStyle _style = OverlayBorderStyle.NavigatingBlue;
    private string _statusMessage = string.Empty;
    private bool _borderVisible = true;
    private int _frameIndex;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // Strictly non-activating & click-through so chiaki-ng NEVER loses foreground focus or controller input!
            cp.ExStyle |= WsExLayered | WsExTransparent | WsExToolWindow | WsExTopMost | WsExNoActivate;
            return cp;
        }
    }

    public StreamBorderOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;

        _hasCustomFrames = TryLoadCustomRobotFrames();

        _animTimer = new System.Windows.Forms.Timer { Interval = 115 };
        _animTimer.Tick += (_, _) =>
        {
            _frameIndex = (_frameIndex + 1) % 6;
            RenderLayeredFrame();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Exclude this overlay from CopyFromScreen / DWM capture so WinRT OCR sees only chiaki-ng behind it!
        try
        {
            _ = SetWindowDisplayAffinity(Handle, WdaExcludeFromCapture);
        }
        catch
        {
            // Older Windows 10 builds ignore gracefully (our badge sits top-right outside Switcher/Home title ROIs anyway).
        }
    }

    public void UpdateOverlay(
        Rectangle targetBounds,
        OverlayBorderStyle style,
        string statusMessage,
        bool borderVisible = true)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateOverlay(targetBounds, style, statusMessage, borderVisible));
            return;
        }

        if (targetBounds.Width > 100 && targetBounds.Height > 100)
        {
            _targetBounds = targetBounds;
            if (Bounds != targetBounds)
            {
                Bounds = targetBounds;
            }
        }

        _style = style;
        _statusMessage = statusMessage;
        _borderVisible = borderVisible;

        if (!Visible)
        {
            Show();
            _animTimer.Start();
        }

        RenderLayeredFrame();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Stop();
            _animTimer.Dispose();
            foreach (var bmp in _customFrames)
            {
                bmp?.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    private void RenderLayeredFrame()
    {
        if (IsDisposed || !IsHandleCreated || Width < 100 || Height < 100)
        {
            return;
        }

        using var surface = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(surface))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(0, 0, 0, 0));

            if (_borderVisible)
            {
                var accent = _style switch
                {
                    OverlayBorderStyle.SuccessEmerald => Color.FromArgb(245, 16, 185, 129),
                    OverlayBorderStyle.HandoffAmber => Color.FromArgb(245, 245, 158, 11),
                    _ => Color.FromArgb(235, 59, 130, 246)
                };

                var glow = _style switch
                {
                    OverlayBorderStyle.SuccessEmerald => Color.FromArgb(75, 16, 185, 129),
                    OverlayBorderStyle.HandoffAmber => Color.FromArgb(75, 245, 158, 11),
                    _ => Color.FromArgb(75, 59, 130, 246)
                };

                using (var glowPen = new Pen(glow, 12f))
                {
                    g.DrawRectangle(glowPen, 6, 6, Width - 12, Height - 12);
                }

                using (var crispPen = new Pen(accent, 4f))
                {
                    g.DrawRectangle(crispPen, 2, 2, Width - 5, Height - 5);
                }

                DrawAutolaunchCardWithRobot(g, accent);
            }
        }

        CommitArgbBitmapToLayeredWindow(surface);
    }

    private void DrawAutolaunchCardWithRobot(Graphics g, Color accent)
    {
        const int cardW = 480;
        const int cardH = 106;
        // Centered at top of the stream viewport so it's unmistakable when the autolauncher is driving vs done!
        var cardX = Math.Max(16, (Width - cardW) / 2);
        var cardY = 20;
        var cardRect = new Rectangle(cardX, cardY, cardW, cardH);

        using (var shadowPath = CreateRoundedPath(new Rectangle(cardX, cardY + 4, cardW, cardH), 16))
        using (var shadowBrush = new SolidBrush(Color.FromArgb(145, 0, 0, 0)))
        {
            g.FillPath(shadowBrush, shadowPath);
        }

        using (var cardPath = CreateRoundedPath(cardRect, 16))
        using (var bgBrush = new LinearGradientBrush(
            cardRect,
            Color.FromArgb(238, 10, 15, 28),
            Color.FromArgb(232, 17, 25, 44),
            LinearGradientMode.Horizontal))
        using (var borderPen = new Pen(Color.FromArgb(220, accent.R, accent.G, accent.B), 2.2f))
        {
            g.FillPath(bgBrush, cardPath);
            g.DrawPath(borderPen, cardPath);
        }

        var spriteBox = new Rectangle(cardX + 12, cardY + 9, 88, 88);
        if (_hasCustomFrames && _customFrames[_frameIndex] is Bitmap customBmp)
        {
            g.DrawImage(customBmp, spriteBox);
        }
        else
        {
            DrawProceduralRobotAndDualSenseFrame(g, spriteBox, _frameIndex, accent);
        }

        var textX = spriteBox.Right + 12;
        var textMaxW = cardRect.Right - textX - 14;

        using var badgeFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        using var titleFont = new Font("Segoe UI Semibold", 10.4f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 8.2f, FontStyle.Regular);

        var badgeColor = _style switch
        {
            OverlayBorderStyle.SuccessEmerald => Color.FromArgb(255, 110, 231, 183),
            OverlayBorderStyle.HandoffAmber => Color.FromArgb(255, 253, 224, 71),
            _ => Color.FromArgb(255, 147, 197, 253)
        };

        using var accentBrush = new SolidBrush(badgeColor);
        using var whiteBrush = new SolidBrush(Color.FromArgb(252, 241, 245, 249));
        using var mutedBrush = new SolidBrush(Color.FromArgb(215, 148, 163, 184));

        var headerLabel = _style switch
        {
            OverlayBorderStyle.SuccessEmerald => "KYCHI AUTOLAUNCHER • CONTROLLER IS YOURS!",
            OverlayBorderStyle.HandoffAmber => "AUTOLAUNCH STOPPED • CONTROLLER IS YOURS!",
            _ => "AUTOLAUNCHING GAME • HANDS OFF CONTROLLER"
        };

        g.DrawString(headerLabel, badgeFont, accentBrush, new RectangleF(textX, cardY + 13, textMaxW, 18));

        var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
        g.DrawString(_statusMessage, titleFont, whiteBrush, new RectangleF(textX, cardY + 33, textMaxW, 40), format);

        var footerHint = _style == OverlayBorderStyle.NavigatingBlue
            ? "Keyboard & mouse locked • Press Esc or any gamepad button to take over"
            : "All controls unlocked — have fun!";
        g.DrawString(footerHint, subFont, mutedBrush, new RectangleF(textX, cardY + 75, textMaxW, 18));
    }

    /// <summary>
    /// Procedural 6-frame alpha-layered animation: a tiny robot peeking over &amp; gripping a big two-tone
    /// PS5 DualSense controller, moving its left and right hands across the D-pad, sticks, and face buttons.
    /// </summary>
    private static void DrawProceduralRobotAndDualSenseFrame(Graphics g, Rectangle box, int frame, Color accent)
    {
        var cx = box.X + box.Width / 2f;
        var cy = box.Y + box.Height / 2f;

        // 6-frame hand target offsets (Left hand shifts between D-pad & Left Stick; Right hand taps Cross/Triangle/Stick)
        ReadOnlySpan<(float lx, float ly, float rx, float ry, float bobY, int activeBtn)> poses =
        [
            (-19f,  8f,  19f,  9f,  0.0f, 0), // Frame 0: Both hands neutral on grips/buttons
            (-22f,  4f,  13f, 14f, -1.5f, 1), // Frame 1: Left hand presses D-Pad, Right hand reaches Left-Stick/Cross
            (-13f, 14f,  21f,  4f,  0.5f, 2), // Frame 2: Left hand flicks Left Stick, Right hand taps Triangle/Top
            (-20f,  6f,  23f,  9f, -1.8f, 3), // Frame 3: Left hand taps D-Pad Right, Right hand taps Circle
            (-15f, 13f,  18f, 12f,  0.8f, 1), // Frame 4: Both hands press inward (Cross!)
            (-21f,  7f,  14f, 15f, -1.0f, 0)  // Frame 5: Right hand flicks Right Stick, robot antenna bobs
        ];

        var pose = poses[frame % 6];

        // --- 1. Tiny Robot Head & Torso (behind top of the oversized DualSense) ---
        var headW = 28f;
        var headH = 20f;
        var headX = cx - headW / 2f;
        var headY = box.Y + 8f + pose.bobY;

        // Antenna with blinking tip
        using (var antPen = new Pen(Color.FromArgb(230, 148, 163, 184), 2.2f))
        {
            g.DrawLine(antPen, cx, headY, cx, headY - 6f);
        }
        using (var tipBrush = new SolidBrush(frame % 2 == 0
            ? Color.FromArgb(255, 56, 189, 248)
            : Color.FromArgb(255, accent.R, accent.G, accent.B)))
        {
            g.FillEllipse(tipBrush, cx - 3f, headY - 9f, 6f, 6f);
        }

        // Robot metallic head
        using (var headPath = CreateRoundedPath(Rectangle.Round(new RectangleF(headX, headY, headW, headH)), 6))
        using (var headBrush = new SolidBrush(Color.FromArgb(245, 71, 85, 105)))
        using (var headOutline = new Pen(Color.FromArgb(240, 203, 213, 225), 1.5f))
        {
            g.FillPath(headBrush, headPath);
            g.DrawPath(headOutline, headPath);
        }

        // Dark visor + glowing cyan eyes that glance toward whichever hand is pressing
        var eyeShiftX = (pose.rx + pose.lx) * 0.18f;
        using (var visorBrush = new SolidBrush(Color.FromArgb(245, 15, 23, 42)))
        {
            g.FillRectangle(visorBrush, headX + 4f, headY + 5f, headW - 8f, 9f);
        }
        using (var eyeBrush = new SolidBrush(Color.FromArgb(255, 56, 189, 248)))
        {
            g.FillEllipse(eyeBrush, cx - 7f + eyeShiftX, headY + 7f, 4.5f, 4.5f);
            g.FillEllipse(eyeBrush, cx + 2.5f + eyeShiftX, headY + 7f, 4.5f, 4.5f);
        }

        // --- 2. Big Two-Tone PS5 DualSense Controller (foreground) ---
        var padY = cy + 8f;

        // Left & Right White DualSense Handles/Wings
        using (var shellWhite = new SolidBrush(Color.FromArgb(248, 241, 245, 249)))
        using (var shellDark = new SolidBrush(Color.FromArgb(248, 24, 30, 42)))
        using (var shellOutline = new Pen(Color.FromArgb(220, 100, 116, 139), 1.4f))
        {
            var oldTransform = g.Transform;

            // Left grip wing
            g.TranslateTransform(cx - 21f, padY + 8f);
            g.RotateTransform(22f);
            g.FillEllipse(shellWhite, -11f, -19f, 22f, 38f);
            g.DrawEllipse(shellOutline, -11f, -19f, 22f, 38f);
            g.Transform = oldTransform;

            // Right grip wing
            g.TranslateTransform(cx + 21f, padY + 8f);
            g.RotateTransform(-22f);
            g.FillEllipse(shellWhite, -11f, -19f, 22f, 38f);
            g.DrawEllipse(shellOutline, -11f, -19f, 22f, 38f);
            g.Transform = oldTransform;

            // Center bridge body (white top + black lower analog bridge)
            g.FillRectangle(shellWhite, cx - 22f, padY - 11f, 44f, 20f);
            g.FillEllipse(shellDark, cx - 19f, padY - 1f, 38f, 20f);

            // Touchpad (trapezoid/rounded center) with glowing PlayStation blue lightbar trim
            using var lightbarPen = new Pen(Color.FromArgb(245, 59, 130, 246), 2.0f);
            g.FillRectangle(shellWhite, cx - 12f, padY - 11f, 24f, 12f);
            g.DrawLine(lightbarPen, cx - 13f, padY - 10f, cx - 11f, padY + 1f);
            g.DrawLine(lightbarPen, cx + 13f, padY - 10f, cx + 11f, padY + 1f);

            // D-Pad (left cluster)
            using var btnBrush = new SolidBrush(Color.FromArgb(230, 148, 163, 184));
            g.FillRectangle(btnBrush, cx - 24f, padY - 5f, 9f, 3f);
            g.FillRectangle(btnBrush, cx - 21f, padY - 8f, 3f, 9f);

            // Face buttons (right cluster) — flash active button!
            using var activeBtnBrush = new SolidBrush(Color.FromArgb(255, 56, 189, 248));
            g.FillEllipse(pose.activeBtn == 2 ? activeBtnBrush : btnBrush, cx + 18f, padY - 9f, 3.8f, 3.8f); // Triangle
            g.FillEllipse(pose.activeBtn == 3 ? activeBtnBrush : btnBrush, cx + 22f, padY - 5f, 3.8f, 3.8f); // Circle
            g.FillEllipse(pose.activeBtn == 1 ? activeBtnBrush : btnBrush, cx + 18f, padY - 1f, 3.8f, 3.8f); // Cross
            g.FillEllipse(btnBrush, cx + 14f, padY - 5f, 3.8f, 3.8f);                                        // Square

            // Dual Analog Sticks
            using var stickBrush = new SolidBrush(Color.FromArgb(255, 15, 23, 42));
            using var stickRim = new Pen(Color.FromArgb(210, 100, 116, 139), 1.2f);
            g.FillEllipse(stickBrush, cx - 14f, padY + 3f, 9f, 9f);
            g.DrawEllipse(stickRim, cx - 14f, padY + 3f, 9f, 9f);
            g.FillEllipse(stickBrush, cx + 5f, padY + 3f, 9f, 9f);
            g.DrawEllipse(stickRim, cx + 5f, padY + 3f, 9f, 9f);
        }

        // --- 3. Articulated Little Robot Arms & Pincer Hands Moving Over the Controller! ---
        using (var armPen = new Pen(Color.FromArgb(245, 148, 163, 184), 3.2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        })
        using (var handBrush = new SolidBrush(Color.FromArgb(255, 56, 189, 248)))
        using (var sparkPen = new Pen(Color.FromArgb(220, 125, 211, 252), 1.5f))
        {
            var shoulderY = headY + headH - 2f;
            var leftHandPt = new PointF(cx + pose.lx, cy + pose.ly);
            var rightHandPt = new PointF(cx + pose.rx, cy + pose.ry);

            var leftElbow = new PointF(cx - 24f, (shoulderY + leftHandPt.Y) * 0.5f - 2f);
            var rightElbow = new PointF(cx + 24f, (shoulderY + rightHandPt.Y) * 0.5f - 2f);

            g.DrawLines(armPen, [new PointF(cx - 12f, shoulderY), leftElbow, leftHandPt]);
            g.DrawLines(armPen, [new PointF(cx + 12f, shoulderY), rightElbow, rightHandPt]);

            g.FillEllipse(handBrush, leftHandPt.X - 3.8f, leftHandPt.Y - 3.8f, 7.6f, 7.6f);
            g.FillEllipse(handBrush, rightHandPt.X - 3.8f, rightHandPt.Y - 3.8f, 7.6f, 7.6f);

            // Tiny tap action spark lines on active frames
            if (pose.activeBtn > 0)
            {
                var activePt = frame % 2 == 1 ? leftHandPt : rightHandPt;
                g.DrawLine(sparkPen, activePt.X - 6f, activePt.Y - 6f, activePt.X - 9f, activePt.Y - 9f);
                g.DrawLine(sparkPen, activePt.X + 6f, activePt.Y - 6f, activePt.X + 9f, activePt.Y - 9f);
            }
        }
    }

    private bool TryLoadCustomRobotFrames()
    {
        var robotDir = Path.Combine(AppContext.BaseDirectory, "wwwroot", "assets", "robot");
        if (!Directory.Exists(robotDir))
        {
            return false;
        }

        for (var i = 0; i < 6; i++)
        {
            var candidate = Path.Combine(robotDir, $"frame_{i + 1}.png");
            if (!File.Exists(candidate))
            {
                return false;
            }
        }

        try
        {
            for (var i = 0; i < 6; i++)
            {
                _customFrames[i] = new Bitmap(Path.Combine(robotDir, $"frame_{i + 1}.png"));
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void CommitArgbBitmapToLayeredWindow(Bitmap bitmap)
    {
        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = IntPtr.Zero;
        var oldBitmap = IntPtr.Zero;

        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = SelectObject(memDc, hBitmap);

            var topPos = new Win32Point { X = Left, Y = Top };
            var winSize = new Win32Size { Width = bitmap.Width, Height = bitmap.Height };
            var srcPos = new Win32Point { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };

            _ = UpdateLayeredWindow(Handle, screenDc, ref topPos, ref winSize, memDc, ref srcPos, 0, ref blend, UlwAlpha);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero)
            {
                _ = SelectObject(memDc, oldBitmap);
            }
            if (hBitmap != IntPtr.Zero)
            {
                _ = DeleteObject(hBitmap);
            }
            if (memDc != IntPtr.Zero)
            {
                _ = DeleteDC(memDc);
            }
            if (screenDc != IntPtr.Zero)
            {
                _ = ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }

    private static GraphicsPath CreateRoundedPath(Rectangle bounds, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
