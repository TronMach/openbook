namespace OpenBook.Desktop;

/// <summary>
/// The tray icon's "Reset password…" window: whose password, and the new one twice. The server checks the rules (length,
/// common passwords) and answers with why when it refuses; this only checks that the two match.
/// </summary>
internal sealed class ResetPasswordForm : Form
{
    private readonly ComboBox _user;
    private readonly TextBox _password;
    private readonly TextBox _confirm;
    private readonly Label _problem;

    public ResetPasswordForm(IReadOnlyList<string> users)
    {
        Text = "Reset an OpenBook password";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        ShowInTaskbar = true;
        TopMost = true;

        _user = new ComboBox { Width = 280, DropDownStyle = users.Count > 0 ? ComboBoxStyle.DropDownList : ComboBoxStyle.Simple };
        _user.Items.AddRange([.. users]);
        if (users.Count > 0)
            _user.SelectedIndex = 0;
        _password = new TextBox { Width = 280, UseSystemPasswordChar = true };
        _confirm = new TextBox { Width = 280, UseSystemPasswordChar = true };
        _problem = new Label { AutoSize = true, MaximumSize = new Size(300, 0), ForeColor = Color.Firebrick };
        var ok = new Button { Text = "Reset password", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            if (Username.Length == 0)
                _problem.Text = "Choose whose password to reset.";
            else if (_password.Text != _confirm.Text)
                _problem.Text = "The two passwords don't match.";
            else
                DialogResult = DialogResult.OK;
        };
        AcceptButton = ok;
        CancelButton = cancel;

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        layout.Controls.AddRange(
        [
            new Label { Text = "Username", AutoSize = true }, _user,
            new Label { Text = "New password (at least 12 characters)", AutoSize = true }, _password,
            new Label { Text = "New password again", AutoSize = true }, _confirm,
            _problem,
            new Label { Text = "Anyone signed in with it is signed out, and its passkeys are removed.", AutoSize = true, MaximumSize = new Size(300, 0) },
        ]);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true };
        buttons.Controls.AddRange([ok, cancel]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
    }

    public string Username => _user.Text.Trim();

    public string Password => _password.Text;

    /// <summary>Shows why the server refused, keeping what was typed.</summary>
    public void Refused(string reason) => _problem.Text = reason;
}
