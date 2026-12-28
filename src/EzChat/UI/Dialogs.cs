using EzChat.Core;
using EzChat.Security;

namespace EzChat.UI;

/// <summary>Diálogos próprios, porque o MessageBox do Windows apareceria nas capturas.</summary>
internal static class Dialogs
{
    private sealed class DialogForm : GuardedForm
    {
        private readonly FlowLayoutPanel _body = new()
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoSize = true, Padding = new Padding(12, 12, 12, 6),
        };
        private readonly FlowLayoutPanel _buttons = new()
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8),
        };

        public DialogForm(string title, IWin32Window? owner)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = owner is null;
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Controls.Add(_body);
            Controls.Add(_buttons);
        }

        public T Put<T>(T control) where T : Control { _body.Controls.Add(control); return control; }

        public void Label(string text) =>
            Put(new Label { Text = text, AutoSize = true, MaximumSize = new Size(360, 0), Margin = new Padding(3, 3, 3, 8) });

        // Acrescentados da direita para a esquerda.
        public void Button(string text, DialogResult result)
        {
            var button = new Button
            {
                Text = text, DialogResult = result, AutoSize = true, MinimumSize = new Size(80, 26), UseVisualStyleBackColor = true,
            };
            _buttons.Controls.Add(button);
            if (result == DialogResult.Cancel) CancelButton = button;
            else AcceptButton = button;
        }
    }

    public static void Notice(IWin32Window? owner, string text)
    {
        using var form = new DialogForm("EzChat", owner);
        form.Label(text);
        form.Button("OK", DialogResult.OK);
        form.ShowDialog(owner);
    }

    private static bool _showingError;

    /// <summary>Erro inesperado na interface. Um aviso por vez, para não empilhar janelas.</summary>
    public static void Error(Exception e)
    {
        if (_showingError) return;
        _showingError = true;
        try
        {
            Notice(Form.ActiveForm, e is IOException or UnauthorizedAccessException
                ? "Não foi possível gravar seus dados, então a última ação pode não ter sido salva.\n\n" +
                  "Confira se há espaço em disco e se a pasta de dados do EzChat ainda existe.\n\nDetalhe: " + e.Message
                : "Ocorreu um erro inesperado. Se ele se repetir, feche e abra o EzChat.\n\nDetalhe: " + e.Message);
        }
        finally { _showingError = false; }
    }

    public static bool Confirm(IWin32Window? owner, string text, string yes)
    {
        using var form = new DialogForm("EzChat", owner);
        form.Label(text);
        form.Button("Cancelar", DialogResult.Cancel);
        form.Button(yes, DialogResult.OK);
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public static string? Prompt(IWin32Window? owner, string title, string label, string value)
    {
        using var form = new DialogForm(title, owner);
        form.Label(label);
        var box = form.Put(new TextBox { Text = value, Width = 280, MaxLength = 40 });
        form.Button("Cancelar", DialogResult.Cancel);
        form.Button("OK", DialogResult.OK);
        form.Shown += (_, _) => { box.Focus(); box.SelectAll(); };
        return form.ShowDialog(owner) == DialogResult.OK && box.Text.Trim() != "" ? box.Text.Trim() : null;
    }

    /// <summary>Mostra o código de segurança. Retorna true se a verificação mudou.</summary>
    public static bool Verify(IWin32Window owner, ChatStore store, Contact contact)
    {
        using var form = new DialogForm("Código de segurança", owner);
        form.Label($"Compare este código com o que aparece para {contact.Name}, pessoalmente ou por telefone. " +
            "Se forem iguais, ninguém está interceptando a conversa.");
        var groups = Identity.SafetyCode(store.Identity.Id, contact.Id).Split(' ');
        form.Put(new Label
        {
            Text = string.Join("\n", groups.Chunk(4).Select(row => string.Join("  ", row))),
            Font = new Font("Consolas", 14), AutoSize = true, BorderStyle = BorderStyle.Fixed3D,
            BackColor = SystemColors.Window, ForeColor = SystemColors.WindowText, Padding = new Padding(10), Margin = new Padding(3, 3, 3, 8),
        });
        form.Label(contact.Verified ? "Situação: verificado." : "Situação: ainda não verificado.");
        form.Button("Fechar", DialogResult.Cancel);
        form.Button(contact.Verified ? "Desfazer verificação" : "Os códigos são iguais", DialogResult.OK);
        if (form.ShowDialog(owner) != DialogResult.OK) return false;
        store.SetVerified(contact.Id, !contact.Verified);
        return true;
    }
}
