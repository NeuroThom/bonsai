using Bonsai.Design;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace Bonsai
{
    /// <summary>
    /// Asks the user to confirm a package install which a plugin requested. The dialog may take
    /// the focus while the user is typing elsewhere, so no single key accepts it. No button has
    /// a mnemonic, and the default button, the Enter key and the Escape key all cancel. The
    /// install button acts only when it is clicked, or when the user has moved the focus to it.
    /// </summary>
    sealed class PackageInstallDialog : Form
    {
        internal const string Caption = "Install Package";
        internal const string InstallText = "Install";
        internal const string CancelText = "Cancel";

        readonly Button cancelButton;

        public PackageInstallDialog(PackageInstallInfo package)
        {
            if (package == null)
            {
                throw new ArgumentNullException(nameof(package));
            }

            SuspendLayout();
            AutoScaleDimensions = new SizeF(6F, 13F);
            AutoScaleMode = AutoScaleMode.Font;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Padding = new Padding(12);
            Text = Caption;

            var icon = new PictureBox
            {
                Image = SystemIcons.Question.ToBitmap(),
                SizeMode = PictureBoxSizeMode.AutoSize,
                Margin = new Padding(0, 0, 12, 0)
            };

            var message = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(420, 0),
                Margin = new Padding(0, 0, 0, 16),
                UseMnemonic = false,
                Text = PackageInstallService.FormatConfirmation(package)
            };

            var installButton = new Button
            {
                AutoSize = true,
                DialogResult = DialogResult.OK,
                MinimumSize = new Size(88, 0),
                TabIndex = 1,
                UseMnemonic = false,
                Text = InstallText
            };

            cancelButton = new Button
            {
                AutoSize = true,
                DialogResult = DialogResult.Cancel,
                MinimumSize = new Size(88, 0),
                TabIndex = 0,
                UseMnemonic = false,
                Text = CancelText
            };

            var buttons = new FlowLayoutPanel
            {
                Anchor = AnchorStyles.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft,
                Margin = Padding.Empty,
                WrapContents = false
            };
            buttons.Controls.Add(cancelButton);
            buttons.Controls.Add(installButton);

            var layout = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 2,
                Margin = Padding.Empty
            };
            layout.Controls.Add(icon, 0, 0);
            layout.Controls.Add(message, 1, 0);
            layout.Controls.Add(buttons, 0, 1);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);

            AcceptButton = cancelButton;
            CancelButton = cancelButton;
            ActiveControl = cancelButton;
            ResumeLayout(performLayout: true);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            cancelButton.Focus();
        }

        /// <summary>
        /// Shows the dialog over the editor window, and returns whether the user chose to install.
        /// </summary>
        public static bool Confirm(IWin32Window owner, PackageInstallInfo package)
        {
            using var dialog = new PackageInstallDialog(package);
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }
}
