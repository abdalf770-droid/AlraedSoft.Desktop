using System;
using System.Drawing;
using System.Windows.Forms;
using AlraedSoft.Desktop.Models;
using AlraedSoft.Desktop.Services;
using AlraedSoft.Desktop.UI.Theme;

namespace AlraedSoft.Desktop.UI.Forms;

public sealed class LandingShowcaseForm : Form
{
    private readonly AuthAndAdminService _auth;

    public LandingShowcaseForm(AuthAndAdminService auth)
    {
        _auth = auth;
        Text = "الرائد سوفت المحاسبي — المنصة السحابية الشاملة للإدارة والمبيعات";
        Size = new Size(1080, 700);
        MinimumSize = new Size(880, 600);
        StartPosition = FormStartPosition.CenterParent;
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        BackColor = ErpTheme.Canvas;
        Font = ErpTheme.BodyFont;
        Icon = ErpTheme.LoadAppIcon();

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = 420,
            IsSplitterFixed = true,
        };

        // Right panel: Hero & Features overview
        var leftShowcase = new Panel { Dock = DockStyle.Fill, BackColor = ErpTheme.Navy, Padding = new Padding(26), AutoScroll = true };
        var heroPic = new PictureBox
        {
            Dock = DockStyle.Top,
            Height = 200,
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = ErpTheme.LoadAssetImage("landing-hero.jpg") ?? ErpTheme.LoadAssetImage("logo.png"),
        };
        var lblHeadline = new Label
        {
            Text = "الرائد سوفت المحاسبي ERP",
            Dock = DockStyle.Top,
            Height = 42,
            Font = new Font("Tahoma", 17f, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleRight,
        };
        var lblPitch = new Label
        {
            Text = "منظومة محاسبية ومخزنية متكاملة تعمل سحابياً عبر PostgreSQL (Neon) ومحلياً دون انقطاع (Offline Sync)، وتدعم 7 أنشطة تجارية متخصصة بدقة محاسبية كاملة:",
            Dock = DockStyle.Top,
            Height = 56,
            Font = ErpTheme.BodyFont,
            ForeColor = Color.FromArgb(219, 234, 254),
        };
        var lblBullets = new Label
        {
            Text = "• شجرة حسابات من 19 حساباً وقيود مزدوجة آلية وميزان مراجعة وقوائم مالية\n" +
                   "• نقاط بيع سريعة (F1-F9) + طباعة حرارية 80/58مم و A4 + باركود Code128B + ZATCA QR\n" +
                   "• تعدد المخازن والجرد والتحويل + تتبع تواريخ الانتهاء FEFO + التالف والراكد\n" +
                   "• الموردين والعملاء وأعمار الديون + ولاء العملاء + الرواتب والسلف والعمولات\n" +
                   "• وحدات متخصصة للعيادات الطبية والفنادق والشقق المفروشة والملابس والإلكترونيات\n" +
                   "• استيراد فواتير الشراء بالذكاء الاصطناعي + نسخ احتياطي واستعادة وتصدير Excel و PDF",
            Dock = DockStyle.Fill,
            Font = new Font("Tahoma", 9.5f),
            ForeColor = Color.White,
            Padding = new Padding(0, 10, 0, 0),
        };
        leftShowcase.Controls.Add(lblBullets);
        leftShowcase.Controls.Add(lblPitch);
        leftShowcase.Controls.Add(lblHeadline);
        leftShowcase.Controls.Add(heroPic);

        // Left panel: Request Trial Account Form
        var trialPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(26), AutoScroll = true };
        var lblTrialTitle = new Label
        {
            Text = "طلب تجربة مجانية أو فتح حساب متجر جديد",
            Dock = DockStyle.Top,
            Height = 36,
            Font = ErpTheme.TitleFont,
            ForeColor = ErpTheme.Navy,
        };
        var lblTrialSub = new Label
        {
            Text = "سجّل بيانات نشاطك التجاري ليصل الطلب فوراً إلى لوحة مالك المنصة وتفعيل اشتراكك.",
            Dock = DockStyle.Top,
            Height = 32,
            ForeColor = ErpTheme.TextMuted,
        };

        var formStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(0, 8, 0, 8),
        };

        TextBox AddField(string label, int width = 340, bool multiline = false)
        {
            formStack.Controls.Add(new Label { Text = label, AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(0, 8, 0, 3) });
            var tb = new TextBox { Width = width, Multiline = multiline, Height = multiline ? 70 : 28 };
            formStack.Controls.Add(tb);
            return tb;
        }

        var txtBiz = AddField("اسم النشاط / المتجر:");
        var txtOwner = AddField("اسم المالك / المسؤول:");
        var txtPhone = AddField("رقم الهاتف / الواتساب:");

        formStack.Controls.Add(new Label { Text = "نوع النشاط التجاري:", AutoSize = true, Font = ErpTheme.BoldFont, Margin = new Padding(0, 8, 0, 3) });
        var cmbType = new ComboBox { Width = 340, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var kv in BusinessTypes.All)
            cmbType.Items.Add(new ComboItem(kv.Key, kv.Value.Label));
        cmbType.SelectedIndex = 0;
        formStack.Controls.Add(cmbType);

        var txtNotes = AddField("ملاحظات إضافية:", 340, multiline: true);

        var btnSubmit = ErpTheme.CreateButton("إرسال طلب التجربة الآن", ErpTheme.Emerald, 220, 38);
        var btnGoLogin = ErpTheme.CreateOutlineButton("العودة لشاشة الدخول", ErpTheme.Navy, 170, 36);
        btnSubmit.Margin = new Padding(0, 14, 0, 6);
        btnGoLogin.Margin = new Padding(0, 4, 0, 6);

        btnSubmit.Click += async (_, _) =>
        {
            var bt = (cmbType.SelectedItem as ComboItem)?.Code ?? "general";
            await ErpTheme.RunSafeAsync(this, async () =>
            {
                await _auth.SubmitTrialRequestAsync(txtBiz.Text, txtOwner.Text, txtPhone.Text, bt, txtNotes.Text);
                txtBiz.Clear(); txtOwner.Clear(); txtPhone.Clear(); txtNotes.Clear();
            }, "تم إرسال طلب التجربة المجانية بنجاح! سيتواصل معك فريق الدعم قريباً.");
        };
        btnGoLogin.Click += (_, _) => Close();

        formStack.Controls.Add(btnSubmit);
        formStack.Controls.Add(btnGoLogin);

        trialPanel.Controls.Add(formStack);
        trialPanel.Controls.Add(lblTrialSub);
        trialPanel.Controls.Add(lblTrialTitle);

        split.Panel1.Controls.Add(trialPanel);
        split.Panel2.Controls.Add(leftShowcase);
        Controls.Add(split);
    }

    private sealed record ComboItem(string Code, string Label)
    {
        public override string ToString() => Label;
    }
}
