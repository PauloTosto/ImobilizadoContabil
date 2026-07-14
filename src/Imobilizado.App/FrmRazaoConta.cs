using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Contabil.Core;
using OfficeOpenXml;
using OfficeOpenXml.Style;

namespace Imobilizado.App
{
    /// <summary>
    /// Razão de uma conta específica — espelha o FrmRazaoContabil do ApoioContabil2020 (chamado
    /// pelo botão Razão do balancete): parte do SALDO ANTERIOR e vai acumulando lançamento a
    /// lançamento (débito soma, crédito subtrai), mostrando a contrapartida de cada linha.
    /// Ordem: data, débitos antes dos créditos, doc.fiscal, doc.
    /// </summary>
    public sealed class FrmRazaoConta : Form
    {
        private DataGridView dgv;
        private Label lblDescricao, lblResumo;
        private Button btnExcel;

        private readonly string _conta, _descricao;
        private readonly decimal _sdoAnt;
        private readonly DateTime _inicio, _fim;
        private List<LinhaRazao> _linhas;

        private sealed class LinhaRazao
        {
            public DateTime Data { get; set; }
            public decimal Saldo { get; set; }
            public decimal Debito { get; set; }
            public decimal Credito { get; set; }
            public string DocFisc { get; set; }
            public string Doc { get; set; }
            public string Contrapartida { get; set; }
            public string Historico { get; set; }
        }

        /// <param name="movs">movimentos do período JÁ apurados (mesma fonte do balancete: pareados/filtrados).</param>
        public FrmRazaoConta(IEnumerable<EngineSaldo.Mov> movs, PlanoContas plano, string conta,
            string descricao, decimal sdoAnterior, DateTime inicio, DateTime fim)
        {
            _conta = (conta ?? "").Trim();
            _descricao = (descricao ?? "").Trim();
            _sdoAnt = sdoAnterior;
            _inicio = inicio; _fim = fim;

            Text = $"Razão da conta {_conta}";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(900, 460);
            Size = new Size(1060, 600);
            MontarUI();
            Montar(movs, plano);
        }

        private void MontarUI()
        {
            var topo = new Panel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(8) };
            lblDescricao = new Label { Location = new Point(8, 6), AutoSize = true, Font = new Font(Font.FontFamily, 10f, FontStyle.Bold) };
            var lblPer = new Label { Location = new Point(8, 28), AutoSize = true, ForeColor = Color.DimGray };
            lblPer.Text = $"Período {_inicio:dd/MM/yyyy} a {_fim:dd/MM/yyyy}";
            btnExcel = new Button { Text = "Exportar Excel…", Location = new Point(860, 12), Width = 140, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            btnExcel.Click += (s, e) => ExportarExcel();
            topo.Controls.AddRange(new Control[] { lblDescricao, lblPer, btnExcel });

            dgv = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                AutoGenerateColumns = true,
            };
            lblResumo = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0), Font = new Font(Font, FontStyle.Bold) };

            Controls.Add(dgv);
            Controls.Add(topo);
            Controls.Add(lblResumo);
        }

        private void Montar(IEnumerable<EngineSaldo.Mov> movs, PlanoContas plano)
        {
            lblDescricao.Text = $"{_conta} — {_descricao.Trim()}";
            _linhas = new List<LinhaRazao>();

            // 1ª linha: SALDO ANTERIOR (dia anterior ao início), como no Contabil2020
            _linhas.Add(new LinhaRazao
            {
                Data = _inicio.AddDays(-1), Historico = "SALDO ANTERIOR",
                Debito = 0, Credito = 0, Saldo = _sdoAnt, Doc = "", DocFisc = "", Contrapartida = "",
            });

            // resolve cada lado para NUMCONTA (o movimento traz apelido DESC2/código de banco)
            string R(string lado) => plano?.Resolver(lado) ?? (lado ?? "").Trim();

            var doPeriodo = movs
                .Select(m => new { m, deb = R(m.Debito), cred = R(m.Credito) })
                .Where(x => x.deb == _conta || x.cred == _conta)
                .OrderBy(x => x.m.Data, StringComparer.Ordinal)
                .ThenBy(x => x.deb == _conta ? 0 : 1)          // débitos antes dos créditos (igual ao Contabil2020)
                .ThenBy(x => x.m.DocFisc ?? "", StringComparer.Ordinal)
                .ThenBy(x => x.m.Doc ?? "", StringComparer.Ordinal)
                .ToList();

            decimal sdo = _sdoAnt;
            foreach (var x in doPeriodo)
            {
                bool ehDebito = x.deb == _conta;
                sdo += ehDebito ? x.m.Valor : -x.m.Valor;
                _linhas.Add(new LinhaRazao
                {
                    Data = DateTime.ParseExact(x.m.Data, "yyyyMMdd", null),
                    Debito = ehDebito ? x.m.Valor : 0,
                    Credito = ehDebito ? 0 : x.m.Valor,
                    Saldo = sdo,
                    Doc = (x.m.Doc ?? "").Trim(),
                    DocFisc = (x.m.DocFisc ?? "").Trim(),
                    Contrapartida = ehDebito ? x.cred : x.deb,
                    Historico = (x.m.Historico ?? "").Trim(),
                });
            }

            dgv.DataSource = _linhas;
            void Col(string n, string t, int w, bool dir = false, string fmt = null)
            {
                if (!dgv.Columns.Contains(n)) return;
                dgv.Columns[n].HeaderText = t; dgv.Columns[n].FillWeight = w;
                if (fmt != null) dgv.Columns[n].DefaultCellStyle.Format = fmt;
                if (dir) dgv.Columns[n].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            Col("Data", "Data", 10, false, "dd/MM/yyyy");
            Col("Saldo", "SALDO (R$)", 13, true, "N2");
            Col("Debito", "Débito (R$)", 12, true, "N2");
            Col("Credito", "Crédito (R$)", 12, true, "N2");
            Col("DocFisc", "Doc.Fiscal", 12);
            Col("Doc", "Doc.", 12);
            Col("Contrapartida", "Contrapartida", 12);
            Col("Historico", "Histórico", 34);
            // a linha do saldo anterior em negrito
            if (dgv.Rows.Count > 0) dgv.Rows[0].DefaultCellStyle.Font = new Font(dgv.Font, FontStyle.Bold);

            decimal totD = _linhas.Sum(l => l.Debito), totC = _linhas.Sum(l => l.Credito);
            lblResumo.Text = $"{_linhas.Count - 1} lançamentos | Anterior {_sdoAnt:N2} + Débitos {totD:N2} − Créditos {totC:N2} = Saldo {(_linhas.Count > 0 ? _linhas[_linhas.Count - 1].Saldo : _sdoAnt):N2}";
        }

        private void ExportarExcel()
        {
            using (var dlg = new SaveFileDialog
            {
                DefaultExt = "xlsx", Filter = "Excel (*.xlsx)|*.xlsx", AddExtension = true,
                FileName = $"Razao_{_conta}_{_inicio:yyyyMMdd}_{_fim:yyyyMMdd}.xlsx",
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using (var pkg = new ExcelPackage())
                    {
                        var ws = pkg.Workbook.Worksheets.Add("RAZAO");
                        ws.Cells[1, 1].Value = $"Razão {_conta} — {_descricao}   (período {_inicio:dd/MM/yyyy} a {_fim:dd/MM/yyyy})";
                        ws.Cells[1, 1, 1, 8].Merge = true;
                        ws.Cells[1, 1].Style.Font.Bold = true;

                        string[] cab = { "Data", "SALDO (R$)", "Débito (R$)", "Crédito (R$)", "Doc.Fiscal", "Doc.", "Contrapartida", "Histórico" };
                        for (int c = 0; c < cab.Length; c++)
                        {
                            ws.Cells[3, c + 1].Value = cab[c];
                            ws.Cells[3, c + 1].Style.Font.Bold = true;
                            ws.Cells[3, c + 1].Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
                        }
                        int r = 4;
                        foreach (var l in _linhas)
                        {
                            ws.Cells[r, 1].Value = l.Data; ws.Cells[r, 1].Style.Numberformat.Format = "dd/mm/yyyy";
                            ws.Cells[r, 2].Value = l.Saldo;
                            ws.Cells[r, 3].Value = l.Debito;
                            ws.Cells[r, 4].Value = l.Credito;
                            ws.Cells[r, 5].Value = l.DocFisc;
                            ws.Cells[r, 6].Value = l.Doc;
                            ws.Cells[r, 7].Value = l.Contrapartida;
                            ws.Cells[r, 8].Value = l.Historico;
                            for (int c = 2; c <= 4; c++) ws.Cells[r, c].Style.Numberformat.Format = "#,##0.00";
                            if (r == 4) ws.Cells[r, 1, r, 8].Style.Font.Bold = true;   // saldo anterior
                            r++;
                        }
                        ws.Cells[3, 1, r - 1, 8].AutoFitColumns();
                        pkg.SaveAs(new System.IO.FileInfo(dlg.FileName));
                    }
                    MessageBox.Show(this, "Razão exportado:\n" + dlg.FileName, "Concluído", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Erro ao exportar:\n" + ex.Message, "Razão", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
    }
}
