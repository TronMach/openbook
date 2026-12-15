namespace OpenBook.ServerSetup;

/// <summary>
/// The steps, one page each. For the office's own people (and customers too, if ticked), with Tailscale: what this is for, an
/// account, Tailscale on this computer, its name and HTTPS, connecting OpenBook, and what to do next. For customers only,
/// with Cloudflare (L24), where this copy offers it: an account, a web name, connecting, and what's next. Each page says
/// what the step is for and why it's safe, checks what it can, and says what's wrong in plain words. Written for someone
/// who has never set up a network.
/// </summary>
internal sealed class SetupForm : Form
{
    /// <summary>A step: its name, what draws it, and whether the next may be opened.</summary>
    private sealed record Step(string Name, Action Draw, Func<bool> Ready);

    private readonly Step[] _tailscale;
    private readonly Step[] _cloudflare;
    private readonly FlowLayoutPanel _stepList = new() { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Left, Width = 210, Padding = new Padding(12), BackColor = SystemColors.ControlLight, AccessibleName = "Steps", AccessibleRole = AccessibleRole.List };
    private Label[] _stepLabels = [];
    private readonly Label _title = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 14f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8) };
    private readonly FlowLayoutPanel _body = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill };
    private readonly Button _back = new() { Text = "< &Back", AutoSize = true };
    private readonly Button _next = new() { Text = "&Next >", AutoSize = true };
    private readonly Button _close = new() { Text = "&Close", AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly CheckBox _customers = new()
    {
        Text = "Customers also open invoice links, the customer portal, or pay online from OpenBook",
        AutoSize = true,
        Margin = new Padding(0, 8, 0, 8),
    };

    private readonly RadioButton _onlyCustomers = new() { Text = "Customers only: they open invoice links or the customer portal, or pay online", AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
    private readonly RadioButton _ownPeople = new() { Text = "Our own people, working from home or on the road", AutoSize = true, Margin = new Padding(0, 4, 0, 4), Checked = true };
    private readonly FlowLayoutPanel _who = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AccessibleName = "Who reaches OpenBook from outside?", AccessibleRole = AccessibleRole.Grouping };
    private readonly CancellationTokenSource _closing = new();

    private Step[] _steps;
    private int _step;
    private Status? _status;
    private Outcome? _connected;
    private bool _busy;

    public SetupForm(bool customers)
    {
        Text = "OpenBook Server - Reach from outside";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(900, 620);
        MinimumSize = new Size(700, 500);
        Font = SystemFonts.MessageBoxFont;
        _customers.Checked = customers;

        _tailscale =
        [
            new("What this does", Welcome, () => true),
            new("A Tailscale account", Account, () => true),
            new("Tailscale on this computer", ThisComputer, () => _status is { Installed: true, SignedIn: true }),
            new("Name and HTTPS", NameAndHttps, () => _status is { HttpsReady: true }),
            new("Connect OpenBook", ConnectPage, () => _connected is { Done: true } || (_status?.Staff is not null && (!_customers.Checked || _status.Customers is not null))),
            new("What's next", Finished, () => true),
        ];
        _cloudflare =
        [
            new("What this does", Welcome, () => true),
            new("A Cloudflare account", CloudflareAccount, () => true),
            new("A web name", WebName, () => true),
            new("Connect OpenBook", CloudflareConnect, () => _connected is { Done: true } || _status?.Cloudflare is { Address: not null, Connected: true }),
            new("What's next", CloudflareFinished, () => true),
        ];
        _steps = _tailscale;
        _who.Controls.AddRange([_ownPeople, _onlyCustomers]);
        // Drawn again once the click is over: the buttons themselves are on the page.
        _onlyCustomers.CheckedChanged += (_, _) => BeginInvoke(() =>
        {
            _steps = _onlyCustomers.Checked ? _cloudflare : _tailscale;
            _connected = null;
            ListSteps();
            Go(0);
            (_onlyCustomers.Checked ? _onlyCustomers : _ownPeople).Focus();
        });
        ListSteps();

        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 16, 20, 8), ColumnCount = 1, RowCount = 2 };
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(_title, 0, 0);
        page.Controls.Add(_body, 0, 1);
        _body.SizeChanged += (_, _) => FitText();
        // Text wraps to the page's width, so it only ever scrolls down (the order of these matters to Windows Forms).
        _body.AutoScroll = false;
        _body.HorizontalScroll.Enabled = false;
        _body.HorizontalScroll.Visible = false;
        _body.HorizontalScroll.Maximum = 0;
        _body.AutoScroll = true;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(12) };
        buttons.Controls.AddRange([_close, _next, _back]);
        _back.Click += (_, _) => Go(_step - 1);
        _next.Click += (_, _) => Go(_step + 1);
        CancelButton = _close;

        base.Controls.Add(page);
        base.Controls.Add(buttons);
        base.Controls.Add(_stepList);
        Shown += async (_, _) =>
        {
            await RefreshStatusAsync();
            if (_status is { Cloudflare: { Offered: true } cloudflare, Staff: null } && (cloudflare.Address is not null || cloudflare.Unfinished))
                _onlyCustomers.Checked = true;
            Go(0);
        };
        // A set-up that's running stops where it safely can; OpenBook gives its Cloudflare access up by itself.
        FormClosed += (_, _) => _closing.Cancel();
    }

    private bool OffersCloudflare => _status?.Cloudflare is { Offered: true };

    private void ListSteps()
    {
        foreach (var label in _stepLabels)
            label.Dispose();
        _stepList.Controls.Clear();
        _stepLabels = [.. _steps.Select((s, i) => new Label { Text = $"{i + 1}. {s.Name}", AutoSize = true, Margin = new Padding(0, 4, 0, 4), AccessibleRole = AccessibleRole.ListItem })];
        _stepList.Controls.AddRange(_stepLabels);
    }

    private void Go(int step)
    {
        if (_busy || step < 0 || step >= _steps.Length)
            return;
        _step = step;
        for (var i = 0; i < _stepLabels.Length; i++)
        {
            _stepLabels[i].Font = new Font(Font, i == step ? FontStyle.Bold : FontStyle.Regular);
            _stepLabels[i].AccessibleDescription = i == step ? "current step" : i < step ? "done" : null;
        }

        _title.Text = _steps[step].Name;
        _body.SuspendLayout();
        // The choices live on from page to page; the rest is made again.
        _customers.Parent?.Controls.Remove(_customers);
        _who.Parent?.Controls.Remove(_who);
        foreach (Control control in _body.Controls.Cast<Control>().ToList())
            control.Dispose();

        _body.Controls.Clear();
        _steps[step].Draw();

        _body.ResumeLayout();
        FitText();
        _back.Enabled = step > 0;
        _next.Visible = step < _steps.Length - 1;
        UpdateNext();
        _title.Focus();
    }

    private void UpdateNext() => _next.Enabled = !_busy && _steps[_step].Ready();

    // ---- Pages ----

    private void Welcome()
    {
        Say("This sets up OpenBook so it can be reached away from this office: by your own people working from home or on the road, and, if you like, by customers opening the links OpenBook sends them.");
        if (OffersCloudflare)
        {
            Heading("Who needs to reach OpenBook from outside?");
            Row(_who);
            Say("Need both? Do one, then run this again for the other. Customers with Cloudflare need only a browser and get a web address of your own; your own people with Tailscale each install an app, and OpenBook's sign-in page stays off the internet.");
        }

        if (_onlyCustomers.Checked)
        {
            CloudflareWelcome();
            return;
        }

        Heading("How it stays safe");
        Say("Your own people reach OpenBook through Tailscale, a private network between your own devices. OpenBook's sign-in page is never put on the open internet: a device has to be on your Tailscale network to even see it. You add each person's devices yourself.");
        Say("Customers, if you tick the box below, reach only the pages meant for them (invoice links, the customer portal, payment pages). Those come in through a separate door of OpenBook that answers nothing else: no sign-in page, no books.");
        Row(_customers);
        Say("Leave it unticked if customers only get invoices as PDF attachments. You can run this again later to change your mind.");
        Heading("What you'll need");
        Say("About 15 minutes; an email address for a Tailscale account (a work address is best, see the next step); and to be signed in to Windows on this computer as the person who will look after it. Nothing here costs money: Tailscale's free plan covers a small office.");
        if (_status is { Staff: { } staff })
        {
            Heading("Already set up");
            Say($"OpenBook is already reachable for your own people at {staff}" + (_status.Customers is { } c ? $", and customers' links use {c}." : "."));
            var off = Button("Stop reaching OpenBook from outside", async () =>
            {
                if (MessageBox.Show(this, "OpenBook will no longer be reachable from outside the office: people at home lose access, and customers' links stop opening. People in the office aren't affected. Go ahead?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                var outcome = await Commands.DisconnectAsync();
                _connected = null;
                await RefreshStatusAsync();
                MessageBox.Show(this, outcome.Message, Text, MessageBoxButtons.OK, outcome.Done ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                Redraw(0);
            });
            Row(off);
        }
    }

    private void Account()
    {
        Say("Tailscale is a company that connects your devices into a private network, called a tailnet. OpenBook isn't made by Tailscale and pays nothing to it; it's used here because it's free for a small office, needs no changes to your router, and gives OpenBook a proper secure (HTTPS) address.");
        Heading("Make the account");
        Say("1. Press \"Open Tailscale's sign-up page\" below. It opens in your browser.");
        Say("2. Sign up with a work email account (Google, Microsoft or another listed there). Use one that belongs to the business rather than someone's personal address, so the account stays with the business if people change.");
        Say("3. If Tailscale asks questions about how you'll use it, any answer is fine.");
        Row(Button("Open Tailscale's sign-up page", () => { Commands.Open("https://login.tailscale.com/start"); return Task.CompletedTask; }));
        Heading("What Tailscale can and can't see");
        Say("Tailscale knows the account's email address, the names and kinds of devices you add, their internet addresses, and when they connect: it needs these to connect your devices. It can't see your books: what passes between your devices is encrypted end to end. Customers' pages are encrypted on this computer too, so Tailscale's relays pass them on without reading them.");
        Say("Already have a Tailscale account for the business? Use that one, and go on.");
    }

    private void ThisComputer()
    {
        Say("Tailscale has to be installed on this computer, the one that keeps the books, and signed in with the account from step 2.");
        Say("1. Press \"Open Tailscale's download page\", download Tailscale for Windows and run it. Windows asks whether to let it make changes: choose Yes.");
        Say("2. When it's installed, Tailscale asks you to sign in (or click its icon by the clock, then Log in). Sign in with the account from step 2.");
        Say("3. Come back here and press \"Check again\".");
        Row(Button("Open Tailscale's download page", () => { Commands.Open("https://tailscale.com/download/windows"); return Task.CompletedTask; }),
            Button("Check again", async () => { await RefreshStatusAsync(); Redraw(2); }));
        Result(_status switch
        {
            null => ("OpenBook couldn't ask Tailscale yet. Press Check again.", false),
            { Installed: false } => ("Not yet: Tailscale isn't installed on this computer.", false),
            { SignedIn: false, Problem: { } problem } => (problem, false),
            { SignedIn: false } => ("Tailscale is installed but not signed in. Click its icon by the clock and sign in.", false),
            _ => ($"Tailscale is installed and signed in. This computer is \"{_status.Machine}\" on your tailnet \"{_status.Tailnet}\".", true),
        });
    }

    private void NameAndHttps()
    {
        Say("OpenBook needs a secure (HTTPS) address, so passwords and passkeys are safe on the way. Tailscale gives one, made of this computer's name and your tailnet's name:");
        Say(_status?.DnsName is { } name ? $"    https://{name}" : "    (Tailscale hasn't named this computer yet.)", bold: true);
        Heading("Before you turn HTTPS on: check the names");
        Say("Turning HTTPS on adds this computer's name and your tailnet's name to public lists of certificates that anyone can search. That's normal for every secure website, but it means the names shouldn't say anything private.");
        Say($"• This computer's name is \"{_status?.Machine ?? "?"}\". If it's a person's name or says anything private, change it: open Tailscale's Machines page, click the ... beside this computer, choose Edit machine name, and use something plain such as openbook.");
        Say($"• Your tailnet's name is \"{_status?.Tailnet ?? "?"}\". New accounts get a random one (like tail1234.ts.net), which is good. If yours has your name or your email in it, open the DNS page, choose Rename tailnet, and pick one of the random names offered. Decide now: a tailnet name can't be changed back once HTTPS has used it.");
        Row(Button("Open the Machines page", () => { Commands.Open("https://login.tailscale.com/admin/machines"); return Task.CompletedTask; }));
        Heading("Turn on HTTPS");
        Say("On Tailscale's DNS page, make sure MagicDNS is on, then under HTTPS Certificates choose Enable HTTPS and confirm. Then come back and press \"Check again\".");
        Row(Button("Open the DNS page", () => { Commands.Open("https://login.tailscale.com/admin/dns"); return Task.CompletedTask; }),
            Button("Check again", async () => { await RefreshStatusAsync(); Redraw(3); }));
        Result(_status switch
        {
            { HttpsReady: true } => ("HTTPS is turned on for your tailnet.", true),
            { SignedIn: false } => ("Tailscale isn't signed in on this computer: go back a step.", false),
            _ => ("HTTPS isn't turned on yet (or Tailscale hasn't noticed: wait a minute and check again).", false),
        });
    }

    private void ConnectPage()
    {
        Say("Pressing \"Connect OpenBook\" does this, on this computer only:");
        Say("• Makes sure OpenBook has its separate door for customers' pages, and believes the addresses Tailscale passes on, so OpenBook sees which device each person is on. If its settings file needs those, OpenBook restarts once: anyone using it right now will need to reload the page.");
        Say("• Turns on Tailscale's \"Run unattended\", so OpenBook stays reachable when nobody is signed in to Windows here.");
        Say($"• Publishes OpenBook on your tailnet, for your own people: {(_status?.DnsName is { } n ? $"https://{n}" : "this computer's Tailscale address")}.");
        if (_customers.Checked)
            Say($"• Publishes only the customers' door to the internet with Tailscale Funnel: {(_status?.DnsName is { } d ? $"https://{d}:8443" : "the same address, port 8443")}. The first time, Tailscale may ask you to allow Funnel: a page opens for that.");
        else
            Say("• Customers' pages are not published (you didn't tick that on the first page).");
        Row(Button("Connect OpenBook", async () =>
        {
            _connected = await Commands.ConnectAsync(_customers.Checked);
            if (_connected.PageToOpen is { } page)
                Commands.Open(page);
            await RefreshStatusAsync();
            Redraw(4);
        }));
        if (_connected is { } outcome)
        {
            Result((outcome.Message, outcome.Done));
            foreach (var note in outcome.Notes ?? [])
                Say("• " + note);
            if (outcome.PageToOpen is { } page)
                Row(Button("Open Tailscale's page again", () => { Commands.Open(page); return Task.CompletedTask; }));
        }
        else if (_status is { Staff: { } staff })
        {
            Result(($"Already connected: {staff}" + (_status.Customers is { } c ? $" for your people, {c} for customers." : "."), true));
        }
    }

    private void Finished()
    {
        var staff = _connected?.Staff ?? _status?.Staff;
        var customers = _connected?.Customers ?? _status?.Customers;
        if (staff is null)
        {
            Say("OpenBook isn't connected yet: go back to step 5.");
            return;
        }

        Say("OpenBook can now be reached from outside the office.");
        Address("Your own people open", staff);
        if (customers is not null)
            Address("Customers' links use", customers);
        Heading("Finish in OpenBook (a few minutes)");
        Say("Press the button below. It opens OpenBook at its new address, on the page that finishes the set-up: it puts the customers' address into their links, helps you add a passkey and choose that only approved devices may sign in, and checks everything works.");
        Row(Button("Open OpenBook at the new address", () => { Commands.Open(staff + "/settings/system/outside"); return Task.CompletedTask; }));
        Heading("Each person who works away from the office");
        Say("1. Invite them to your tailnet: on Tailscale's Users page, choose Invite users.");
        Say("2. They install Tailscale on their computer or phone (tailscale.com/download), sign in with the invitation, and keep it connected.");
        Say($"3. They open OpenBook at {staff}, in the office too. Passkeys only work at the address they were made at, so everyone should use this one address from now on.");
        Row(Button("Open the Users page", () => { Commands.Open("https://login.tailscale.com/admin/users"); return Task.CompletedTask; }));
        Say("Keep this computer on, awake and connected to Tailscale while people work. You can run this again from the Start menu (OpenBook Server - Reach from outside) to check it or turn it off.");
    }

    // ---- Customers only, with Cloudflare ----

    private void CloudflareWelcome()
    {
        Heading("How it stays safe");
        Say("Customers reach only the pages meant for them (invoice links, the customer portal, payment pages). Those come in through a separate door of OpenBook that answers nothing else: no sign-in page, no books. Nothing is opened in your router or firewall.");
        Heading("What you'll need");
        Say("About 15 minutes; an email address for a Cloudflare account (free); and a web name there, which usually costs about $10 to $15 a year. It's best to buy one just for OpenBook: step 3 says why.");
        if (_status?.Cloudflare is not { } cloudflare || (cloudflare.Address is null && !cloudflare.Unfinished))
            return;
        Heading(cloudflare.Address is null ? "Started, but not finished" : "Already set up");
        Say(cloudflare.Address is null ? "An earlier try stopped part way. Go on to \"Connect OpenBook\" to finish it, or stop it here."
            : $"Customers' links use {cloudflare.Address}. " + (cloudflare.Connected ? "The connector on this computer is running." : "The connector on this computer isn't running: go on to \"Connect OpenBook\" to put it right."));
        Row(Button("Stop customers' links", () => StopCloudflareAsync(hereOnly: false)),
            Button("Stop only this computer's connector", () => StopCloudflareAsync(hereOnly: true)));
        Say("The first signs in to Cloudflare and takes everything away that OpenBook made there. The second needs no Cloudflare: links stop opening at once, but you tidy up your Cloudflare account yourself.");
    }

    private async Task StopCloudflareAsync(bool hereOnly)
    {
        if (MessageBox.Show(this, "Links already sent to customers will stop opening. Your own people aren't affected. Go ahead?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        var progress = Progress();
        var outcome = await Commands.TalkAsync(hereOnly ? ["outside-cloudflare-disconnect", "--here-only"] : ["outside-cloudflare-disconnect"],
            text => progress.Text = text, _ => Task.FromResult<Reply?>(null), _closing.Token);
        _connected = null;
        await RefreshStatusAsync();
        MessageBox.Show(this, string.Join("\n\n", [outcome.Message, .. outcome.Notes ?? []]), Text, MessageBoxButtons.OK, outcome.Done ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        Redraw(0);
    }

    private void CloudflareAccount()
    {
        Say("Cloudflare is a company that many websites use to be reached safely. OpenBook isn't made by Cloudflare and pays nothing to it; it's used here because customers need only a browser, and nothing has to change in your router.");
        Heading("Make the account");
        Say("1. Press \"Open Cloudflare's sign-up page\" below. It opens in your browser.");
        Say("2. Sign up with an email address that belongs to the business rather than one person's, so the account stays with the business if people change. The free plan is enough.");
        Say("3. Cloudflare sends an email to check the address: open it and follow the link.");
        Say("4. Turn on two-factor sign-in there, under My Profile: whoever gets into this account could send your customers elsewhere.");
        Row(Button("Open Cloudflare's sign-up page", () => { Commands.Open("https://dash.cloudflare.com/sign-up"); return Task.CompletedTask; }));
        Heading("What Cloudflare can and can't see");
        Say("Customers' pages pass through Cloudflare, which could read them on the way: the invoices and statements customers open, and their addresses on the internet. Many businesses accept that. It never sees the rest of your books or your passwords, because only the customers' door is connected. If you'd rather nobody in between could read even those, go back and choose Tailscale, which can do customers' links too.");
        Say("Already have a Cloudflare account for the business? Use that one, and go on.");
    }

    private void WebName()
    {
        Say("Customers' links need a web name in your Cloudflare account, such as smithbooks.com. OpenBook then uses an address in front of it, such as pay.smithbooks.com.");
        Heading("Best: a name just for OpenBook");
        Say("1. Press \"Open Cloudflare\" below and look for Domain registration, then Register domains.");
        Say("2. Search for a name customers will recognize, and buy it. Cloudflare shows the price first; names can't be returned.");
        Say("3. Leave automatic renewal on. If the name runs out, every link you've sent stops opening.");
        Row(Button("Open Cloudflare", () => { Commands.Open("https://dash.cloudflare.com/"); return Task.CompletedTask; }));
        Heading("You already have a web name?");
        Say("If your website or email uses it, be careful: to use it here, the whole name's settings (its nameservers) have to move to Cloudflare, and a setting missed on the way can stop your email. That's why a separate name is easier and safer. OpenBook never moves a name or changes settings it didn't make.");
        Say("Is the name in Cloudflare already, and shown there as Active? Then you can use it: go on. OpenBook only adds one address to it.");
    }

    private void CloudflareConnect()
    {
        var before = _status?.Cloudflare;
        Say("Pressing \"Connect to Cloudflare\" opens Cloudflare in your browser. Sign in, check that it names OpenBook, and choose Allow. Then come back here to choose the address.");
        Say("OpenBook then does the rest:");
        Say("• Makes one address and one connection (a \"tunnel\") in your Cloudflare account, and nothing else there.");
        Say("• Starts a small connector on this computer, which runs whenever the computer does. If OpenBook's settings need its separate door for customers, OpenBook restarts once: anyone using it right now will need to reload the page.");
        Say("• Gives up its access to your Cloudflare account as soon as it's finished.");
        Row(Button(before?.Address is null ? "Connect to Cloudflare" : "Check and repair the connection", async () =>
        {
            _connected = null;
            var progress = Progress();
            _connected = await Commands.TalkAsync(["outside-cloudflare-connect"], text => progress.Text = text, ChooseAddressAsync, _closing.Token);
            await RefreshStatusAsync();
            Redraw(3);
        }));
        if (_connected is { } outcome)
        {
            Result((outcome.Message + (outcome.Done && outcome.Customers is { } made ? $" {made}" : ""), outcome.Done));
            foreach (var note in outcome.Notes ?? [])
                Say("• " + note);
        }
        else if (before is { Address: { } address })
        {
            Result(before.Connected ? ($"Already connected: customers' links use {address}.", true)
                : ($"Customers' links use {address}, but the connector on this computer isn't running.", false));
        }
        else if (before is { Unfinished: true })
        {
            Result(("An earlier try stopped part way. Press the button to finish it.", false));
        }
    }

    /// <summary>The one question: which domain, and the name in front of it. Null when the person changes their mind.</summary>
    private async Task<Reply?> ChooseAddressAsync(Message message)
    {
        var answer = new TaskCompletionSource<Reply?>();
        using var closed = _closing.Token.Register(() => answer.TrySetResult(null));
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 8, 0, 8) };
        var domains = message.Domains ?? [];
        UseWaitCursor = false;
        Activate();
        if (message.Text is { } problem)
            panel.Controls.Add(ResultLabel((problem, false)));

        Button Choice(string text, Func<Reply?> reply)
        {
            var button = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
            button.Click += (_, _) => answer.TrySetResult(reply());
            return button;
        }

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        Control first;
        if (domains.Count == 0)
        {
            panel.Controls.Add(ResultLabel(("You're connected, but this Cloudflare account has no active web name yet. Buy one there (step 3), wait until Cloudflare shows it as Active, then press Look again. OpenBook waits for up to an hour.", false)));
            var open = new Button { Text = "Open Cloudflare", AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
            open.Click += (_, _) => Commands.Open("https://dash.cloudflare.com/");
            buttons.Controls.Add(open);
            first = open;
        }
        else
        {
            var name = new TextBox { Text = "pay", Width = 120, AccessibleName = "Name in front of the web name" };
            var domain = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, AccessibleName = "Web name" };
            domain.Items.AddRange([.. domains.Select(d => d.Name)]);
            domain.SelectedIndex = 0;
            var preview = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 6, 0, 6) };
            void Show() => preview.Text = $"Customers will see: https://{name.Text.Trim().ToLowerInvariant()}.{domain.Text}";
            name.TextChanged += (_, _) => Show();
            domain.SelectedIndexChanged += (_, _) => Show();
            Show();
            panel.Controls.Add(new Label { Text = "Choose the address for customers' links. It can't be changed later without breaking links already sent.", AutoSize = true, MaximumSize = new Size(TextWidth, 0) });
            var parts = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            parts.Controls.AddRange([name, new Label { Text = ".", AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, domain]);
            panel.Controls.Add(parts);
            panel.Controls.Add(preview);
            buttons.Controls.Add(Choice("Use this address", () => new Reply(domain.Text, name.Text)));
            first = name;
        }

        buttons.Controls.AddRange([Choice("Look again", () => new Reply(null, null, Again: true)), Choice("Cancel", () => null)]);
        panel.Controls.Add(buttons);
        _body.Controls.Add(panel);
        _body.ScrollControlIntoView(panel);
        first.Focus();
        var chosen = await answer.Task;
        if (!IsDisposed)
        {
            UseWaitCursor = true;
            _body.Controls.Remove(panel);
            panel.Dispose();
        }

        return chosen;
    }

    private void CloudflareFinished()
    {
        if ((_connected?.Customers ?? _status?.Cloudflare?.Address) is not { } address)
        {
            Say("OpenBook isn't connected yet: go back to step 4.");
            return;
        }

        Say("Customers can now open OpenBook's links from anywhere.");
        Address("Customers' links use", address);
        Heading("Finish in OpenBook (a minute)");
        Say("OpenBook doesn't put this address into its links until you say so. Sign in to OpenBook as an administrator, open Settings → System → Reach from outside, press \"Use this address in customers' links\", then \"Check the address\".");
        Say("Then send yourself an invoice and open its link on your phone, with Wi-Fi turned off, to see what customers see.");
        Heading("From now on");
        Say("Keep this computer on and awake: customers' links open only while it runs. Keep the web name renewed. You can run this again from the Start menu (OpenBook Server - Reach from outside) to check it, repair it or turn it off.");
    }

    // ---- Pieces ----

    /// <summary>A line that says what's going on while a long step runs.</summary>
    private Label Progress()
    {
        var label = new Label { Text = "Starting…", AutoSize = true, MaximumSize = new Size(TextWidth, 0), Margin = new Padding(0, 10, 0, 6), Font = new Font(Font, FontStyle.Bold), AccessibleRole = AccessibleRole.StatusBar };
        _body.Controls.Add(label);
        _body.ScrollControlIntoView(label);
        return label;
    }

    /// <summary>Draws a page again from inside one of its own buttons, while <see cref="Go"/> would wait for it.</summary>
    private void Redraw(int step)
    {
        var was = _busy;
        _busy = false;
        Go(step);
        _busy = was;
    }

    private async Task RefreshStatusAsync()
    {
        try
        {
            _status = await Commands.StatusAsync();
        }
        catch (InvalidOperationException ex)
        {
            _status = null;
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Say(string text, bool bold = false) =>
        _body.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(TextWidth, 0), Margin = new Padding(0, 3, 0, 5), Font = bold ? new Font(Font, FontStyle.Bold) : Font });

    private void Heading(string text) =>
        _body.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(TextWidth, 0), Margin = new Padding(0, 12, 0, 4), Font = new Font(Font.FontFamily, Font.Size + 1.5f, FontStyle.Bold), AccessibleRole = AccessibleRole.StaticText });

    private void Result((string Text, bool Good) result) => _body.Controls.Add(ResultLabel(result));

    private Label ResultLabel((string Text, bool Good) result) => new()
    {
        Text = (result.Good ? "✓ " : "! ") + result.Text,
        AutoSize = true,
        MaximumSize = new Size(TextWidth, 0),
        Margin = new Padding(0, 10, 0, 6),
        Padding = new Padding(8),
        BackColor = result.Good ? Color.FromArgb(225, 242, 229) : Color.FromArgb(253, 236, 206),
        ForeColor = Color.Black,
        AccessibleRole = AccessibleRole.Alert,
    };

    private void Address(string what, string url)
    {
        Say(what + ":");
        var box = new TextBox { Text = url, ReadOnly = true, Width = 420, AccessibleName = what };
        var copy = Button("Copy", () => { Clipboard.SetText(url); return Task.CompletedTask; });
        copy.AccessibleName = "Copy " + what.ToLowerInvariant();
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        row.Controls.AddRange([box, copy]);
        _body.Controls.Add(row);
    }

    private void Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 4, 0, 4) };
        row.Controls.AddRange(controls);
        _body.Controls.Add(row);
    }

    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
        button.Click += async (_, _) =>
        {
            if (_busy)
                return;
            _busy = true;
            UseWaitCursor = true;
            var was = button.Text;
            button.Enabled = _back.Enabled = _next.Enabled = false;
            button.Text = "Working…";
            try
            {
                await action();
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _busy = false;
                UseWaitCursor = false;
                if (!button.IsDisposed)
                {
                    button.Text = was;
                    button.Enabled = true;
                }

                _back.Enabled = _step > 0;
                UpdateNext();
            }
        };
        return button;
    }

    private int TextWidth => Math.Max(300, _body.Width - SystemInformation.VerticalScrollBarWidth - 32);

    // Labels wrap at the page's width.
    private void FitText()
    {
        foreach (Control control in _body.Controls)
        {
            if (control is Label label)
                label.MaximumSize = new Size(TextWidth, 0);
        }
    }
}
