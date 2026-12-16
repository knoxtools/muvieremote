
using System.Drawing;
using System.Windows.Forms;

namespace MuvieRemote.Desktop;

public partial class Form1 : Form
{
    private readonly Label _statusLabel;
    private readonly Button _approveButton;
    private readonly Button _rejectButton;

    public Form1()
    {
        Text = "MUVIE REMOTE - Access Permission";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(620, 390);
        MinimumSize = new Size(620, 390);
        MaximumSize = new Size(620, 390);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Color.FromArgb(20, 25, 35);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);

        var title = new Label
        {
            Text = "MUVIE REMOTE",
            Font = new Font("Segoe UI", 23, FontStyle.Bold),
            ForeColor = Color.FromArgb(80, 170, 255),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(30, 25),
            Size = new Size(540, 50)
        };

        var subtitle = new Label
        {
            Text = "REMOTE ACCESS PERMISSION",
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(30, 85),
            Size = new Size(540, 30)
        };

        var explanation = new Label
        {
            Text =
                "A remote computer is requesting permission to access this PC.\n\n" +
                "Only approve a session if you recognize and trust the person\n" +
                "requesting access.",
            Font = new Font("Segoe UI", 10),
            ForeColor = Color.Gainsboro,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(40, 135),
            Size = new Size(520, 80)
        };

        _statusLabel = new Label
        {
            Text = "NO ACTIVE REMOTE SESSION",
            Font = new Font("Segoe UI", 10, FontStyle.Bold),
            ForeColor = Color.LightGray,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(40, 225),
            Size = new Size(520, 30)
        };

        _approveButton = new Button
        {
            Text = "APPROVE",
            Location = new Point(125, 280),
            Size = new Size(160, 45),
            BackColor = Color.FromArgb(30, 140, 90),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 10, FontStyle.Bold)
        };

        _rejectButton = new Button
        {
            Text = "REJECT",
            Location = new Point(315, 280),
            Size = new Size(160, 45),
            BackColor = Color.FromArgb(170, 55, 55),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 10, FontStyle.Bold)
        };

        _approveButton.Click += (_, _) =>
        {
            _statusLabel.Text =
                "LOCAL DEMO APPROVAL ONLY - NO REMOTE SESSION";
            _statusLabel.ForeColor = Color.LightGreen;

            _approveButton.Enabled = false;
        };

        _rejectButton.Click += (_, _) =>
        {
            _statusLabel.Text = "ACCESS REJECTED";
            _statusLabel.ForeColor = Color.OrangeRed;

            _approveButton.Enabled = false;
            _rejectButton.Enabled = false;
        };

        Controls.Add(title);
        Controls.Add(subtitle);
        Controls.Add(explanation);
        Controls.Add(_statusLabel);
        Controls.Add(_approveButton);
        Controls.Add(_rejectButton);
    }
}
