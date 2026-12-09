using System.Drawing;
using System.Windows.Forms;
using LowPassFilter;

namespace LowPassStudio;

/// <summary>
/// 「濾網對比」的選擇視窗：讓使用者從所有濾網中挑出三種來做並排比較。
/// 三種濾網必須彼此不同。
/// </summary>
public sealed class CompareDialog : Form
{
    private readonly ComboBox[] _cmb = new ComboBox[3];
    private static readonly string[] FamilyShort = { "頻域", "空間域", "進階" };

    /// <summary>使用者確認後的三種濾網（只有按「確定」才有值）。</summary>
    public FilterType[] Selected { get; private set; } = Array.Empty<FilterType>();

    public CompareDialog(IReadOnlyList<FilterType> initial)
    {
        Text = "選擇三種濾網進行對比";
        Font = new Font("Microsoft JhengHei UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 220);

        var all = FilterCatalog.All;
        for (int i = 0; i < 3; i++)
        {
            var cmb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
            foreach (var info in all)
                cmb.Items.Add($"[{FamilyShort[(int)info.Family]}] {info.Name}");
            int idx = Array.IndexOf(all.Select(a => a.Type).ToArray(), initial[Math.Min(i, initial.Count - 1)]);
            cmb.SelectedIndex = idx < 0 ? 0 : idx;
            _cmb[i] = cmb;

            var label = new Label { Text = $"對比 {i + 1}：", AutoSize = true, Location = new Point(20, 30 + i * 46 + 5) };
            cmb.Location = new Point(120, 30 + i * 46);
            Controls.Add(label);
            Controls.Add(cmb);
        }

        var hint = new Label
        {
            Text = "三種濾網使用目前左側的參數（D0、階數、紋波等）。",
            AutoSize = true,
            ForeColor = Color.FromArgb(31, 78, 121),
            Location = new Point(20, 170)
        };
        Controls.Add(hint);

        var ok = new Button { Text = "確定", DialogResult = DialogResult.None, Size = new Size(90, 30), Location = new Point(230, 185) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Size = new Size(90, 30), Location = new Point(325, 185) };
        ok.Click += (_, _) =>
        {
            var picks = _cmb.Select(c => all[c.SelectedIndex].Type).ToArray();
            if (picks.Distinct().Count() < 3)
            {
                MessageBox.Show(this, "請選擇三種不同的濾網。", "選擇有誤", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Selected = picks;
            DialogResult = DialogResult.OK;
            Close();
        };
        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
