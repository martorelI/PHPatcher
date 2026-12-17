using System.Diagnostics;
using PHPatcher.App.Ui;
using PHPatcher.Core;
using static PHPatcher.App.Ui.Text;

namespace PHPatcher.App.Pages;

internal sealed class AboutPage : Page
{
    public AboutPage(MainForm shell) : base(shell, S("About"), S("Version, license and notices."))
    {
        var cards = new CardList();
        var about = cards.Add(new Card(AppInfo.Name + " " + AppInfo.Version, S("Controlled updates of PHP dependencies (Composer) and of the PHP installations of the machine.")));
        about.Add(Make.Label(F("By {0}", AppInfo.Author), Theme.Body, Theme.TextColor));
        about.Add(Link(AppInfo.Repository, AppInfo.Repository));
        about.Add(Link(AppInfo.SupportEmail, "mailto:" + AppInfo.SupportEmail));

        var levels = cards.Add(new Card(S("How the levels work")));
        levels.Add(Make.Note(S("None: only checks; nothing changes.")));
        levels.Add(Make.Note(S("Patch (0.0.X): only bug fixes; the first two numbers never change. The only level allowed for scheduled runs.")));
        levels.Add(Make.Note(S("Minor (0.X.0): new features of the same major; the first number never changes.")));
        levels.Add(Make.Note(S("Major (X.0.0): may break compatibility; composer.json constraints are raised before resolving.")));
        levels.Add(Make.Note(S("Every update is made in an isolated copy, validated (consistency, security audit, tests) and only then applied. If anything fails, the project is left as it was.")));

        var license = cards.Add(new Card(S("License")));
        license.Add(Make.Note(S("PHPatcher is free software under the GNU General Public License version 3 (GPL-3.0-only). It comes with NO WARRANTY: review the plan and keep backups before updating production systems.")));
        license.Add(Link("https://www.gnu.org/licenses/gpl-3.0.html", "https://www.gnu.org/licenses/gpl-3.0.html"));

        var notices = cards.Add(new Card(S("Notices")));
        notices.Add(Make.Note(S("PHPatcher is an independent project. It is not affiliated with, endorsed or sponsored by The PHP Group, the Composer project, Microsoft or GitHub.")));
        notices.Add(Make.Note(S("PHP is a trademark of The PHP Group. Windows and IIS are trademarks of Microsoft Corporation. GitHub is a trademark of GitHub, Inc. Other names belong to their owners.")));
        notices.Add(Make.Note(S("PHP builds are downloaded from windows.php.net and composer.phar from getcomposer.org, with their published SHA-256 checksums; they are not redistributed with PHPatcher.")));
        SetBody(cards);
    }

    private LinkLabel Link(string text, string target)
    {
        var l = new LinkLabel { Text = text, AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, Margin = new Padding(0, 4, 0, 4) };
        l.LinkClicked += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Dialogs.Error(FindForm(), ex.Message);
            }
        };
        return l;
    }
}
