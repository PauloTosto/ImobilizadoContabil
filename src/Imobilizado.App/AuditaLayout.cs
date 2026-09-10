using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Imobilizado.App
{
    /// <summary>
    /// Auditoria de layout: abre cada tela no tamanho real, captura a janela (PrintWindow)
    /// e denuncia todo controle que caiu FORA da área visível do pai. Existe por causa da
    /// armadilha do Anchor=Right em painel recém-criado (ver docs/DECISOES.md).
    /// Uso: --auditalayout &lt;pastaSaidaPng&gt;
    /// </summary>
    internal static class AuditaLayout
    {
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        public static void Rodar(string pastaSaida)
        {
            Directory.CreateDirectory(pastaSaida);
            var telas = new List<Tuple<string, Func<Form>>>
            {
                Tuple.Create<string, Func<Form>>("FrmPrincipal", () => new FrmPrincipal()),
                Tuple.Create<string, Func<Form>>("FrmApropriacao", () => new FrmApropriacao()),
                Tuple.Create<string, Func<Form>>("FrmImobilizado", () => new FrmImobilizado()),
                Tuple.Create<string, Func<Form>>("FrmLancamentos", () => new FrmLancamentos()),
                Tuple.Create<string, Func<Form>>("FrmPlacon", () => new FrmPlacon()),
                Tuple.Create<string, Func<Form>>("FrmLancamentoComposto", () => new FrmLancamentoComposto(null, null, null)),
                Tuple.Create<string, Func<Form>>("FrmLancamento", () => new FrmLancamento(null, null)),
                Tuple.Create<string, Func<Form>>("FrmBalancete", () => new FrmBalancete()),
                Tuple.Create<string, Func<Form>>("FrmExportaAlterData", () => new FrmExportaAlterData()),
                Tuple.Create<string, Func<Form>>("FrmImportaRelaciona", () => new FrmImportaRelaciona()),
                Tuple.Create<string, Func<Form>>("FrmCopiaMovfin", () => new FrmCopiaMovfin()),
                Tuple.Create<string, Func<Form>>("FrmCadCusto", () => new FrmCadCusto()),
                Tuple.Create<string, Func<Form>>("FrmAbsorcao", () => new FrmAbsorcao()),
                Tuple.Create<string, Func<Form>>("FrmRelacEdit", () => new FrmRelacEdit()),
                Tuple.Create<string, Func<Form>>("FrmEntSai", () => new FrmEntSai()),
                Tuple.Create<string, Func<Form>>("FrmBalancoProdutos", () => new FrmBalancoProdutos()),
                Tuple.Create<string, Func<Form>>("FrmGrupoComposto", () => new FrmGrupoComposto(new List<Imobilizado.Dados.LancamentoMovfin>(), null)),
            };

            var totalForaDeArea = 0;
            foreach (var tela in telas)
            {
                Form f = null;
                try
                {
                    f = tela.Item2();
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(0, 0);
                    f.Show();
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(250);
                    Application.DoEvents();

                    var png = Path.Combine(pastaSaida, tela.Item1 + ".png");
                    Capturar(f, png);

                    var achados = new List<string>();
                    Vistoria(f, tela.Item1, achados);
                    totalForaDeArea += achados.Count;
                    Console.WriteLine($"== {tela.Item1} ({f.Width}x{f.Height}) -> {png}");
                    foreach (var a in achados) Console.WriteLine("   FORA: " + a);

                    // O Anchor só mostra a que largura ele foi fotografado quando a janela muda de
                    // tamanho: repete a vistoria no mínimo e num tamanho maior.
                    var original = f.Size;
                    foreach (var tam in new[] { f.MinimumSize.IsEmpty ? original : f.MinimumSize, new Size(original.Width + 320, original.Height + 120) })
                    {
                        f.Size = tam;
                        Application.DoEvents();
                        Capturar(f, Path.Combine(pastaSaida, $"{tela.Item1}_{tam.Width}x{tam.Height}.png"));
                        var outros = new List<string>();
                        Vistoria(f, tela.Item1, outros);
                        totalForaDeArea += outros.Count;
                        foreach (var a in outros) Console.WriteLine($"   FORA (em {tam.Width}x{tam.Height}): " + a);
                    }
                    f.Size = original;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"== {tela.Item1}: FALHOU ({ex.GetType().Name}: {ex.Message})");
                }
                finally
                {
                    if (f != null) { f.Close(); f.Dispose(); }
                }
            }
            Console.WriteLine($"AUDITALAYOUT: {totalForaDeArea} controle(s) fora da área visível.");
        }

        private static void Capturar(Form f, string png)
        {
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                using (var gr = Graphics.FromImage(bmp))
                {
                    var hdc = gr.GetHdc();
                    PrintWindow(f.Handle, hdc, 0);
                    gr.ReleaseHdc(hdc);
                }
                bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>Percorre a árvore e acusa controle cujo retângulo não cabe no cliente do pai.</summary>
        private static void Vistoria(Control pai, string caminho, List<string> achados)
        {
            foreach (Control c in pai.Controls)
            {
                var cli = pai.ClientRectangle;
                var b = c.Bounds;
                var visivel = c.Visible;
                var estouraDireita = b.Right > cli.Right;
                var estouraBaixo = b.Bottom > cli.Bottom;
                var estouraEsquerda = b.Left < cli.Left;
                if (visivel && (estouraDireita || estouraBaixo || estouraEsquerda))
                {
                    // some por completo? (nem um pixel dentro) — é o sintoma do bug do Anchor
                    var sumiu = b.Left >= cli.Right || b.Right <= cli.Left || b.Top >= cli.Bottom || b.Bottom <= cli.Top;
                    achados.Add($"{caminho}/{Nome(c)} bounds={b} cliente-do-pai={cli}{(sumiu ? "  *** INVISÍVEL ***" : "  (cortado)")}");
                }
                Vistoria(c, caminho + "/" + Nome(c), achados);
            }
        }

        private static string Nome(Control c)
        {
            var n = string.IsNullOrEmpty(c.Name) ? c.GetType().Name : c.Name;
            var t = c is Button || c is Label || c is CheckBox ? c.Text : null;
            return string.IsNullOrEmpty(t) ? n : $"{n}[\"{t}\"]";
        }
    }
}
