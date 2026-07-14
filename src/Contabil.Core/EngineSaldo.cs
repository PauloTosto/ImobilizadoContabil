using System;
using System.Collections.Generic;
using System.Globalization;
using Imobilizado.Core.Dbf;

namespace Contabil.Core
{
    /// <summary>
    /// Calcula o saldo das contas — port da fatia do balancete (FLT_BAL.Verifique_Sdos):
    ///
    ///   saldo(conta, até) = PLACON.SDO (âncora, na PLACON.DATA)
    ///                     + Σ débitos − Σ créditos do MOVFIN em (PLACON.DATA, até],
    ///       contando um movimento só se a CONTRAPARTIDA passar em check_conta.
    ///
    /// check_conta(contrapartida): conta se for vazia, ou conta ANALÍTICA
    /// (NUMCONTA[6:8] != "000"). (A exceção de contas financeiras oficiais do Clipper
    /// ainda não é replicada — não afeta as contas de produção/em-curso da apropriação.)
    ///
    /// Apelidos do MOVFIN ("CTA_PG # COELBA") são resolvidos via PLACON.DESC2 → NUMCONTA.
    /// </summary>
    public sealed class EngineSaldo
    {
        private readonly PlanoContas _plano;

        public EngineSaldo(PlanoContas plano)
        {
            _plano = plano ?? throw new ArgumentNullException(nameof(plano));
        }

        /// <summary>check_conta: a contrapartida habilita o movimento a contar no saldo?</summary>
        public bool CheckConta(string contrapartidaRaw)
        {
            var v = (contrapartidaRaw ?? "").Trim();
            if (v.Length == 0) return true;                 // contrapartida vazia conta
            var nc = _plano.Resolver(v);
            return PlanoContas.EhAnalitica(nc);             // só analítica conta
        }

        /// <summary>
        /// Uma conta financeira oficial (banco/caixa) só acumula o movimento quando referenciada
        /// pelo seu CÓDIGO de banco (2 díg) — NÃO pelo apelido. Isso evita dobrar as transferências
        /// entre contas financeiras (gravadas em 2 registros espelhados no MOVFIN: um com o código,
        /// outro com o apelido). Contas não-financeiras sempre contam. Espelha o FLT_BAL:
        /// "DA PRIORIDADE a CONTA FINANCEIRA PELO NUMERO DELA" (tconta = mnemônico do banco, senão DESC2).
        /// </summary>
        private bool ContaPorReferencia(string conta, string ladoRaw)
            => !_plano.EhContaFinanceira(conta) || _plano.EhCodigoBanco(ladoRaw);

        /// <summary>
        /// Saldo de todas as contas até <paramref name="dataLimite"/> ("YYYYMMDD"), numa
        /// única passada pelo MOVFIN. <paramref name="excluir"/> permite ignorar lançamentos
        /// (ex.: o próprio lote SIST_APROP do período, ou manuais de fechamento).
        /// </summary>
        public Dictionary<string, decimal> SaldosAte(string caminhoMovfin, string dataLimite,
            Func<string /*doc*/, string /*data*/, bool> excluir = null)
        {
            // inicia cada conta no seu SDO âncora
            var saldo = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _plano.Contas) saldo[kv.Key] = kv.Value.Sdo;

            var dbf = new DbfReader(caminhoMovfin);
            foreach (var r in dbf.Registros())
            {
                var data = r["DATA"].Trim();
                if (data.Length < 8 || string.Compare(data, dataLimite, StringComparison.Ordinal) > 0) continue;
                if (excluir != null && excluir(r["DOC"].Trim(), data)) continue;

                var debRaw = r["DEBITO"];
                var credRaw = r["CREDITO"];
                var valor = Num(r["VALOR"]);
                var contaD = _plano.Resolver(debRaw);
                var contaC = _plano.Resolver(credRaw);

                // débito na conta: conta se a data > âncora da conta e a contrapartida (crédito) passa em check_conta
                if (contaD != null && _plano.Contas.TryGetValue(contaD, out var cd)
                    && MaiorQueAncora(data, cd.DataAncora) && CheckConta(credRaw) && ContaPorReferencia(contaD, debRaw))
                    saldo[contaD] += valor;

                if (contaC != null && _plano.Contas.TryGetValue(contaC, out var cc)
                    && MaiorQueAncora(data, cc.DataAncora) && CheckConta(debRaw) && ContaPorReferencia(contaC, credRaw))
                    saldo[contaC] -= valor;
            }
            return saldo;
        }

        /// <summary>
        /// Movimento "cru" (apelidos não resolvidos) p/ alimentar a apuração a partir de uma lista
        /// em memória — ex.: a folha do SIST_RURAL já PAREADA (substitui os registros soltos do
        /// MOVFIN nos períodos pré-corte, p/ o balancete bater com o Contabil2020).
        /// </summary>
        public struct Mov
        {
            public string Data;     // "YYYYMMDD"
            public string Debito;   // apelido/cód-banco cru
            public string Credito;  // apelido/cód-banco cru
            public decimal Valor;
            public string Doc;
            public string DocFisc;    // só p/ exibição (razão) — não entra no cálculo
            public string Historico;  // idem
        }

        /// <summary>Apuração de uma conta no período: VAL1 (saldo anterior), VAL2 (débitos), VAL3 (créditos).</summary>
        public struct Apuracao
        {
            public decimal Val1, Val2, Val3;
            public decimal SaldoFinal => Val1 + Val2 - Val3;     // saldo ao fim do período
            public decimal SaldoAnterior => Val1;
            public decimal MovimentoLiquidoCredor => Val3 - Val2; // p/ contas de receita (créditos - débitos)
            public bool TeveMovimento => Val2 != 0 || Val3 != 0;
        }

        /// <summary>
        /// Apura VAL1/VAL2/VAL3 de todas as contas para o período [data1, data2], numa passada
        /// pelo MOVFIN. Espelha FLT_BAL.Verifique_Sdos: VAL1 = SDO âncora + movimentos
        /// (âncora, data1); VAL2 = débitos [data1,data2]; VAL3 = créditos [data1,data2];
        /// sempre filtrando por check_conta(contrapartida).
        /// </summary>
        /// <param name="coletor">
        /// opcional: recebe (numconta, movimento) de CADA movimento contado no PERÍODO (Val2/Val3)
        /// de cada conta — é o que alimenta o razão da conta, garantindo que ele mostre exatamente
        /// as linhas que formam os débitos/créditos do balancete.
        /// </param>
        public Dictionary<string, Apuracao> ApurarPeriodo(string caminhoMovfin, string data1, string data2,
            Func<string, string, bool> excluir = null, IEnumerable<Mov> extra = null,
            Action<string, Mov> coletor = null)
        {
            var ap = new Dictionary<string, Apuracao>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _plano.Contas)
                ap[kv.Key] = new Apuracao { Val1 = kv.Value.Sdo };

            var dbf = new DbfReader(caminhoMovfin);
            foreach (var r in dbf.Registros())
            {
                var data = r["DATA"].Trim();
                if (data.Length < 8 || string.Compare(data, data2, StringComparison.Ordinal) > 0) continue;
                if (excluir != null && excluir(r["DOC"].Trim(), data)) continue;
                Acumula(ap, new Mov
                {
                    Data = data, Debito = r["DEBITO"], Credito = r["CREDITO"], Valor = Num(r["VALOR"]),
                    Doc = r["DOC"], DocFisc = r["DOC_FISC"], Historico = r["HIST"],
                }, data1, coletor);
            }

            // movimentos extra (ex.: folha SIST_RURAL já pareada) — NÃO passam pelo excluir, pois são
            // a substituição curada dos registros soltos já removidos no laço acima.
            if (extra != null)
                foreach (var m in extra)
                {
                    var data = (m.Data ?? "").Trim();
                    if (data.Length < 8 || string.Compare(data, data2, StringComparison.Ordinal) > 0) continue;
                    Acumula(ap, m, data1, coletor);
                }
            return ap;
        }

        /// <summary>Acumula um movimento (débito/crédito crus) na apuração, com check_conta + âncora + referência financeira.</summary>
        private void Acumula(Dictionary<string, Apuracao> ap, Mov mov, string data1, Action<string, Mov> coletor = null)
        {
            string debRaw = mov.Debito, credRaw = mov.Credito, data = (mov.Data ?? "").Trim();
            decimal valor = mov.Valor;
            // FILTRO "PREPARADO P/ CONTABILIDADE" (mesmo do FrmRazão ao montar o PTMOVFIN): descarta o
            // registro INTEIRO se algum lado preenchido não casa com um DESC2 analítico (ex.: lançamento
            // de depreciação gravado com o número cru 32170009, cujo DESC2 é 'ADM # FGTS' — não está apto).
            if (!_plano.ValidoParaContabilidade(debRaw, credRaw)) return;

            var contaD = _plano.Resolver(debRaw);
            var contaC = _plano.Resolver(credRaw);

            // EXCLUI débito == crédito (mesma conta dos dois lados) — o balancete do Contabil2020 ignora
            // esses registros auto-anulados (ex.: salário-família D=IAPAS/C=IAPAS). Saldo não muda (líquido
            // zero), mas as colunas Débito/Crédito do período ficariam infladas se contássemos.
            if (contaD != null && contaD == contaC) return;

            bool antes = string.Compare(data, data1, StringComparison.Ordinal) < 0;

            if (contaD != null && _plano.Contas.TryGetValue(contaD, out var cd)
                && MaiorQueAncora(data, cd.DataAncora) && CheckConta(credRaw) && ContaPorReferencia(contaD, debRaw))
            {
                var a = ap[contaD];
                if (antes) a.Val1 += valor; else { a.Val2 += valor; coletor?.Invoke(contaD, mov); }
                ap[contaD] = a;
            }
            if (contaC != null && _plano.Contas.TryGetValue(contaC, out var cc)
                && MaiorQueAncora(data, cc.DataAncora) && CheckConta(debRaw) && ContaPorReferencia(contaC, credRaw))
            {
                var a = ap[contaC];
                if (antes) a.Val1 -= valor; else { a.Val3 += valor; coletor?.Invoke(contaC, mov); }
                ap[contaC] = a;
            }
        }

        /// <summary>
        /// Saldos com ROLLUP das contas sintéticas: o saldo direto de cada conta é somado nela
        /// e em TODOS os seus ancestrais (definidos pela máscara 1.1.1.2.3 do número, não pelo
        /// GRAU — que vem em branco na maioria das contas). Equivale ao Mat_Sint do FLT_BAL.
        /// </summary>
        public Dictionary<string, decimal> SaldosComRollup(string caminhoMovfin, string dataLimite,
            Func<string, string, bool> excluir = null)
        {
            var direto = SaldosAte(caminhoMovfin, dataLimite, excluir);
            var resultado = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var nc in _plano.Contas.Keys) resultado[nc] = 0m;

            // só as folhas (analíticas) têm saldo próprio; sintéticas são puro rollup das filhas.
            foreach (var kv in _plano.Contas)
            {
                if (!HierarquiaContas.EhAnalitica(kv.Key)) continue;
                direto.TryGetValue(kv.Key, out var d);
                resultado[kv.Key] += d;
                foreach (var anc in HierarquiaContas.Ancestrais(kv.Key))
                    if (resultado.ContainsKey(anc)) resultado[anc] += d;
            }
            return resultado;
        }

        /// <summary>
        /// Apuração (Val1/Val2/Val3) de TODAS as contas com ROLLUP nas sintéticas: as analíticas
        /// têm a sua própria apuração; cada sintética recebe a SOMA das analíticas descendentes
        /// (saldo anterior, débitos e créditos somados separadamente). É o balancete completo —
        /// equivale ao Reload() do FrmBalancete do Contabil2020, mas sem depender do SDO sintético
        /// gravado (rola direto das folhas, como o EngineSaldo já valida 99,7% vs PTPLA).
        /// </summary>
        public Dictionary<string, Apuracao> ApurarPeriodoComRollup(string caminhoMovfin, string data1, string data2,
            Func<string, string, bool> excluir = null, IEnumerable<Mov> extra = null,
            Action<string, Mov> coletor = null)
        {
            var direto = ApurarPeriodo(caminhoMovfin, data1, data2, excluir, extra, coletor);
            var res = new Dictionary<string, Apuracao>(StringComparer.OrdinalIgnoreCase);
            foreach (var nc in _plano.Contas.Keys) res[nc] = new Apuracao();

            foreach (var kv in _plano.Contas)
            {
                if (!HierarquiaContas.EhAnalitica(kv.Key)) continue;     // só folhas têm apuração própria
                if (!direto.TryGetValue(kv.Key, out var a)) continue;
                Acumula(res, kv.Key, a);
                foreach (var anc in HierarquiaContas.Ancestrais(kv.Key))
                    if (res.ContainsKey(anc)) Acumula(res, anc, a);
            }
            return res;
        }

        private static void Acumula(Dictionary<string, Apuracao> d, string conta, Apuracao a)
        {
            var x = d[conta];
            x.Val1 += a.Val1; x.Val2 += a.Val2; x.Val3 += a.Val3;
            d[conta] = x;
        }

        private static bool MaiorQueAncora(string data, string ancora)
            => string.IsNullOrEmpty(ancora) || string.Compare(data, ancora, StringComparison.Ordinal) > 0;

        private static decimal Num(string s)
            => decimal.TryParse((s ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }
}
