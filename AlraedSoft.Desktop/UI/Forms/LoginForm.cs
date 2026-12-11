using System;
using System.Drawing;
using System.Windows.Forms;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop.UI.Forms;

public sealed class LoginForm : Form
{
    private readonly SessionContext _session;
    private readonly AuthAndAdminService _auth;
    private readonly TextBox _txtUsername;
    private readonly TextBox _txtPassword;
    private readonly Button _btnTogglePwd;
    private readonly Button _btnLogin;
    private readonly Panel _feedbackBox;
    private readonly Label _lblFeedback;
    private readonly Label _lblConnState;
    private bool _showPassword;

    public bool LoginSucceeded { get; private set; }

    public LoginForm(SessionContext session, AuthAndAdminService auth)
    {
        _session = session;
        _auth = auth;

        Text = "تسجيل الدخول — الرائد سوفت المحاسبي ERP";
        Size = new Size(940, 580);
        MinimumSize = new Size(840, 520);
        StartPosition = FormStartPosition.CenterScreen;
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        BackColor = ErpTheme.Canvas;
        Font = ErpTheme.BodyFont;
        Icon = ErpTheme.LoadAppIcon();

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22), BackColor = ErpTheme.Canvas };
        var shellCard = ErpTheme.CreateStyledCard(topAccent: ErpTheme.Navy, padding: new Padding(1));
        shellCard.Dock = DockStyle.Fill;

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = 460,
            IsSplitterFixed = true,
            BackColor = ErpTheme.Border,
        };

        // ========== Right Side (RTL Col 1): Login Shell matching login.html ==========
        var loginShell = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };

        // Top Navy Header Banner
        var topHdr = new Panel { Dock = DockStyle.Top, Height = 128, BackColor = ErpTheme.Navy, Padding = new Padding(18, 12, 18, 12) };
        var topHdrBorder = new Panel { Dock = DockStyle.Bottom, Height = 2, BackColor = ErpTheme.RoyalBlue };
        var logoBox = new Panel { Size = new Size(50, 50), BackColor = Color.White, Padding = new Padding(4), Anchor = AnchorStyles.Top };
        logoBox.Controls.Add(new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = ErpTheme.LoadAssetImage("logo.png") ?? ErpTheme.LoadAssetImage("login-visual.jpg"),
        });

        var hdrLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Color.Transparent };
        hdrLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        hdrLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        hdrLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        var logoCenter = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        logoCenter.SizeChanged += (_, _) => logoBox.Location = new Point(Math.Max(0, (logoCenter.Width - logoBox.Width) / 2), 2);
        logoCenter.Controls.Add(logoBox);

        var lblHdrTitle = new Label
        {
            Text = "الرائد سوفت المحاسبي",
            Dock = DockStyle.Fill,
            Font = new Font(ErpTheme.TitleFont.FontFamily, 14f, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        var lblHdrSub = new Label
        {
            Text = "بوابة الدخول إلى النظام المحاسبي ونقاط البيع",
            Dock = DockStyle.Fill,
            Font = ErpTheme.SmallFont,
            ForeColor = Color.FromArgb(203, 213, 225),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        hdrLayout.Controls.Add(logoCenter, 0, 0);
        hdrLayout.Controls.Add(lblHdrTitle, 0, 1);
        hdrLayout.Controls.Add(lblHdrSub, 0, 2);
        topHdr.Controls.Add(hdrLayout);
        topHdr.Controls.Add(topHdrBorder);

        // Footer bar
        var footerBar = new Panel { Dock = DockStyle.Bottom, Height = 42, BackColor = ErpTheme.SurfaceAlt, Padding = new Padding(14, 6, 14, 6) };
        var footerTopBorder = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = ErpTheme.Border };
        _lblConnState = new Label
        {
            Dock = DockStyle.Fill,
            Font = ErpTheme.SmallFont,
            TextAlign = ContentAlignment.MiddleRight,
        };
        UpdateConnectionLabel();
        footerBar.Controls.Add(_lblConnState);
        footerBar.Controls.Add(footerTopBorder);

        // Form Body
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(26, 16, 26, 12), AutoScroll = true };
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.Transparent,
        };

        _feedbackBox = new Panel
        {
            Width = 380,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = false,
            BackColor = ErpTheme.DangerBg,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0, 0, 0, 10),
        };
        _lblFeedback = new Label
        {
            MaximumSize = new Size(356, 0),
            AutoSize = true,
            ForeColor = Color.FromArgb(153, 27, 27),
            Font = ErpTheme.SmallFont,
        };
        _feedbackBox.Controls.Add(_lblFeedback);
        stack.Controls.Add(_feedbackBox);

        stack.Controls.Add(new Label { Text = "اسم المستخدم", AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(0, 2, 0, 4) });
        _txtUsername = new TextBox
        {
            Width = 380,
            Font = new Font(ErpTheme.BodyFont.FontFamily, 11f),
            PlaceholderText = "أدخل اسم المستخدم",
            Margin = new Padding(0, 0, 0, 10),
        };
        stack.Controls.Add(_txtUsername);

        stack.Controls.Add(new Label { Text = "كلمة المرور", AutoSize = true, Font = ErpTheme.BoldFont, ForeColor = ErpTheme.Navy, Margin = new Padding(0, 2, 0, 4) });
        var pwdRow = new FlowLayoutPanel
        {
            Width = 386,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 14),
        };
        _txtPassword = new TextBox
        {
            Width = 330,
            Font = new Font(ErpTheme.BodyFont.FontFamily, 11f),
            UseSystemPasswordChar = true,
            PlaceholderText = "أدخل كلمة المرور",
            Margin = new Padding(0, 0, 0, 0),
        };
        _btnTogglePwd = ErpTheme.CreateOutlineButton("👁️", ErpTheme.TextMuted, 44, 30);
        _btnTogglePwd.Margin = new Padding(0, 0, 6, 0);
        _btnTogglePwd.Click += (_, _) =>
        {
            _showPassword = !_showPassword;
            _txtPassword.UseSystemPasswordChar = !_showPassword;
            _btnTogglePwd.Text = _showPassword ? "🙈" : "👁️";
        };
        pwdRow.Controls.AddRange(new Control[] { _txtPassword, _btnTogglePwd });
        stack.Controls.Add(pwdRow);

        _btnLogin = ErpTheme.CreateButton("تسجيل الدخول", ErpTheme.RoyalBlue, 380, 42);
        _btnLogin.Margin = new Padding(0, 0, 0, 12);
        _btnLogin.Click += async (_, _) => await AttemptLoginAsync();
        stack.Controls.Add(_btnLogin);

        var actionsRow = new FlowLayoutPanel
        {
            Width = 386,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0),
        };
        var btnDbSetup = ErpTheme.CreateOutlineButton("⚙️ إعداد الاتصال السحابي", ErpTheme.Navy, 184, 34);
        var btnShowcase = ErpTheme.CreateOutlineButton("✨ طلب تجربة / نبذة", ErpTheme.Emerald, 184, 34);

        btnDbSetup.Click += (_, _) =>
        {
            using var dlg = new ConnectionSetupDialog(_session.Db);
            dlg.ShowDialog(this);
            UpdateConnectionLabel();
        };
        btnShowcase.Click += (_, _) =>
        {
            using var f = new LandingShowcaseForm(_auth);
            f.ShowDialog(this);
        };
        actionsRow.Controls.Add(btnDbSetup);
        actionsRow.Controls.Add(btnShowcase);
        stack.Controls.Add(actionsRow);

        body.Controls.Add(stack);
        loginShell.Controls.Add(body);
        loginShell.Controls.Add(footerBar);
        loginShell.Controls.Add(topHdr);

        // ========== Left Side (RTL Col 2): Visual Panel matching login-visual-panel ==========
        var brandPanel = new Panel { Dock = DockStyle.Fill, BackColor = ErpTheme.Navy };
        var visualPic = new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = ErpTheme.LoadAssetImage("login-visual.jpg") ?? ErpTheme.LoadAssetImage("feature-pos.jpg"),
        };
        var scrim = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 132,
            BackColor = ErpTheme.NavyDark,
            Padding = new Padding(22, 14, 22, 16),
        };
        var scrimBorder = new Panel { Dock = DockStyle.Top, Height = 2, BackColor = ErpTheme.RoyalBlue };
        var lblScrimTitle = new Label
        {
            Text = "منصة محاسبية سحابية متكاملة",
            Dock = DockStyle.Top,
            Height = 30,
            Font = ErpTheme.TitleFont,
            ForeColor = Color.White,
        };
        var lblScrimBody = new Label
        {
            Text = "نقاط بيع سريعة، محافظ إلكترونية، تعدد مستودعات، سجل تدقيق آمن، ومزامنة سحابية متكاملة مع Neon PostgreSQL تعمل حتى أثناء انقطاع الإنترنت.",
            Dock = DockStyle.Fill,
            Font = ErpTheme.BodyFont,
            ForeColor = Color.FromArgb(226, 232, 240),
        };
        scrim.Controls.Add(lblScrimBody);
        scrim.Controls.Add(lblScrimTitle);
        scrim.Controls.Add(scrimBorder);
        brandPanel.Controls.Add(visualPic);
        brandPanel.Controls.Add(scrim);

        split.Panel1.Controls.Add(loginShell);
        split.Panel2.Controls.Add(brandPanel);
        shellCard.Controls.Add(split);
        outer.Controls.Add(shellCard);
        Controls.Add(outer);

        AcceptButton = _btnLogin;
    }

    private void UpdateConnectionLabel()
    {
        if (_session.Db.IsConfigured)
        {
            _lblConnState.Text = "رابط السحابة (Neon PostgreSQL): مضبوط ومشفّر ✓";
            _lblConnState.ForeColor = ErpTheme.Emerald;
        }
        else
        {
            _lblConnState.Text = "رابط السحابة غير مضبوط — اضغط «إعداد الاتصال السحابي» أو أضف .env";
            _lblConnState.ForeColor = ErpTheme.Amber;
        }
    }

    private void ShowFeedback(string message, bool isInfo)
    {
        _feedbackBox.Visible = !string.IsNullOrWhiteSpace(message);
        _lblFeedback.Text = message;
        _feedbackBox.BackColor = isInfo ? ErpTheme.IndigoBg : ErpTheme.DangerBg;
        _lblFeedback.ForeColor = isInfo ? ErpTheme.RoyalBlue : Color.FromArgb(153, 27, 27);
    }

    private async System.Threading.Tasks.Task AttemptLoginAsync()
    {
        _btnLogin.Enabled = false;
        ShowFeedback("جاري التحقق من اسم المستخدم وكلمة المرور...", isInfo: true);
        try
        {
            var res = await _auth.LoginAsync(_txtUsername.Text, _txtPassword.Text);
            if (res.Success)
            {
                if (res.OfflineModeUsed && !string.IsNullOrWhiteSpace(res.ErrorMessage))
                    ErpTheme.ShowSuccess(res.ErrorMessage, "الوضع المحلي (Offline)");
                LoginSucceeded = true;
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            ShowFeedback(res.ErrorMessage, isInfo: false);
            if (res.RequiresSetup)
            {
                using var dlg = new ConnectionSetupDialog(_session.Db);
                dlg.ShowDialog(this);
                UpdateConnectionLabel();
            }
        }
        finally
        {
            if (!IsDisposed) _btnLogin.Enabled = true;
        }
    }
}
