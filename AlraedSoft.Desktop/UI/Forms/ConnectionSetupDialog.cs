using System;
using System.Drawing;
using System.Windows.Forms;
using AlraedSoft.Desktop.Data;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop.UI.Forms;

public sealed class ConnectionSetupDialog : Form
{
    private readonly DbConnectionManager _db;
    private readonly TextBox _txtDbUrl;
    private readonly TextBox _txtGemini;
    private readonly Label _lblStatus;
    private readonly Button _btnTest;
    private readonly Button _btnSave;

    public ConnectionSetupDialog(DbConnectionManager db)
    {
        _db = db;
        Text = "إعداد الاتصال بقاعدة بيانات السحابة (PostgreSQL / Neon)";
        Size = new Size(640, 390);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        BackColor = Color.White;
        Font = ErpTheme.BodyFont;
        Icon = ErpTheme.LoadAppIcon();

        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20) };

        var lblHdr = new Label
        {
            Text = "ربط تطبيق سطح المكتب بقاعدة البيانات السحابية PostgreSQL (Neon)",
            Dock = DockStyle.Top,
            Height = 32,
            Font = ErpTheme.TitleFont,
            ForeColor = ErpTheme.Navy,
        };
        var lblSub = new Label
        {
            Text = "أدخل رابط DATABASE_URL من لوحة Neon أو استورده تلقائياً من ملف .env (البيانات مشفرة عبر SSL).",
            Dock = DockStyle.Top,
            Height = 28,
            ForeColor = ErpTheme.TextMuted,
        };

        var lblUrl = new Label { Text = "رابط قاعدة البيانات (DATABASE_URL):", Dock = DockStyle.Top, Height = 26, Font = ErpTheme.BoldFont };
        _txtDbUrl = new TextBox
        {
            Text = _db.Config.DatabaseUrl,
            Dock = DockStyle.Top,
            Height = 56,
            Multiline = true,
            RightToLeft = RightToLeft.No,
            Font = new Font("Consolas", 9.5f),
            ScrollBars = ScrollBars.Vertical,
        };

        var lblGem = new Label { Text = "مفتاح Gemini API (اختياري لقراءة فواتير الشراء بالذكاء الاصطناعي):", Dock = DockStyle.Top, Height = 28, Font = ErpTheme.BoldFont, Padding = new Padding(0, 6, 0, 0) };
        _txtGemini = new TextBox
        {
            Text = _db.Config.GeminiApiKey,
            Dock = DockStyle.Top,
            UseSystemPasswordChar = true,
            RightToLeft = RightToLeft.No,
            Font = new Font("Consolas", 9.5f),
        };

        _lblStatus = new Label
        {
            Text = _db.IsConfigured ? "الحالة: تم إعداد رابط قاعدة البيانات." : "الحالة: غير مضبوط حتى الآن.",
            Dock = DockStyle.Top,
            Height = 40,
            ForeColor = _db.IsConfigured ? ErpTheme.Emerald : ErpTheme.Amber,
            Font = ErpTheme.BoldFont,
            Padding = new Padding(0, 10, 0, 0),
        };

        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft };
        _btnSave = ErpTheme.CreateButton("حفظ وإغلاق", ErpTheme.Emerald, 135);
        _btnTest = ErpTheme.CreateButton("اختبار الاتصال الآن", ErpTheme.RoyalBlue, 155);
        var btnClose = ErpTheme.CreateOutlineButton("إلغاء", ErpTheme.TextMuted, 95);

        _btnTest.Click += async (_, _) => await TestAsync();
        _btnSave.Click += (_, _) =>
        {
            _db.UpdateDatabaseUrl(_txtDbUrl.Text, _txtGemini.Text);
            DialogResult = DialogResult.OK;
            Close();
        };
        btnClose.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        btns.Controls.AddRange(new Control[] { _btnSave, _btnTest, btnClose });

        root.Controls.Add(btns);
        root.Controls.Add(_lblStatus);
        root.Controls.Add(_txtGemini);
        root.Controls.Add(lblGem);
        root.Controls.Add(_txtDbUrl);
        root.Controls.Add(lblUrl);
        root.Controls.Add(lblSub);
        root.Controls.Add(lblHdr);
        Controls.Add(root);
    }

    private async System.Threading.Tasks.Task TestAsync()
    {
        _btnTest.Enabled = false;
        _lblStatus.Text = "جاري الاتصال بقاعدة بيانات Neon PostgreSQL...";
        _lblStatus.ForeColor = ErpTheme.RoyalBlue;
        try
        {
            _db.UpdateDatabaseUrl(_txtDbUrl.Text, _txtGemini.Text);
            var (ok, ms, err) = await _db.TestConnectionAsync();
            if (ok)
            {
                _lblStatus.Text = $"تم الاتصال بنجاح! زمن الاستجابة: {ms} مللي ثانية";
                _lblStatus.ForeColor = ErpTheme.Emerald;
            }
            else
            {
                _lblStatus.Text = $"فشل الاتصال: {err}";
                _lblStatus.ForeColor = ErpTheme.Crimson;
            }
        }
        finally
        {
            _btnTest.Enabled = true;
        }
    }
}
