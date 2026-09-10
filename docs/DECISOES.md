# Decisões técnicas — ImobilizadoContabil

Histórico das decisões e descobertas validadas contra os dados reais. Serve para
qualquer dev (e qualquer Claude) entrar com o mesmo contexto. **Sempre validar
empiricamente numa CÓPIA dos dados antes de afirmar que algo funciona.**

## Depreciação (motor)

- Depreciação **linear sobre custo, em Real**:
  `quota_mensal = base * taxa_anual_grupo / 1200`;
  `acumulada(mês) = min(base, dep_inicial + quota * meses_desde_partida)`.
- **base** = `VAL_UFIR` do IMOBIL (nome legado; hoje é Real, 1:1). Não usar
  `VAL_AQUIS` (tem moeda antiga misturada — Cruzeiro/Cr$).
- **taxa** vem da **conta-grupo (grau 4)** do plano, não da analítica
  (ex.: `CONTAB=12265001` → grupo `12265000`).
- **partida** = `DATA_CORR` (fallback `DATA_AQUIS`); dep. inicial = `DEP_UFIR`.
  Deprecia já no mês de aquisição; para em 100%.
- Lançamentos **agregados por par** (resultado, dep. acumulada), `DOC = "SIST_IMOB"`.
- Validação: jan/2024 casa 26/27 vs MOVFIN real (o outlier é um ajuste manual de 2024-01-29).
- Datas vazias gravadas como **data em branco do VFP** via `CTOD('')` (igual ao legado).

## Plano de contas e saldo

- `PlanoContas` resolve **DESC2 → NUMCONTA** (apelidos). Conta **analítica** =
  posições 6-8 do número ≠ "000". Contábil tem DESC2=número; financeira tem apelido
  com "#".
- Contas financeiras: o MOVFIN referencia banco por código `NBANCO` de 2 dígitos
  (ex.: "04") → mapeado para o `CONTAB` do banco via `BANCOS.DBF`.
- Motor de saldo (`EngineSaldo`) e apropriação (`FLT_APRO`) validados ~99,7% vs `PTPLA<ano>`.
- Hierarquia derivada do número (máscara 1.1.1.2.3); `GRAU` é pouco confiável (muitos em branco).

## MOVFIN: identidade e edição

- **`MOV_ID` não é único.** ~13% = 0 (lançamentos gerados: SIST_*), e os não-zero se
  repetem porque **o contador reinicia a cada exercício**. A identidade única de uma
  linha é o **RECNO** (número físico).
- VFPOLEDB aceita `SELECT RECNO() AS NRECNO`, e `WHERE RECNO()=?` em UPDATE/DELETE —
  atinge só a linha certa mesmo com MOV_ID repetido. **Edição/exclusão sempre por RECNO.**
- **RECNO é estável**: `DELETE` no VFP só marca o registro (flag `*`), NÃO renumera.
  Só `PACK`/`ZAP` renumeram — e **nenhum PACK do Ju2 toca o MOVFIN** (verificado nos
  fontes). Logo, identificar por RECNO é seguro no fluxo normal.

## Composto (partida dobrada)

- Estrutura: 1 **mestre** (`OUTRO_ID=0`, um lado da partida com o valor) + N
  **detalhes/meias-entradas** (`OUTRO_ID = MOV_ID do mestre`, o outro lado).
- **Regra de domínio (confirmada pelo usuário): um composto é SEMPRE de um único dia.**
  Grupo multi-dia não existe; aparência multi-dia vinha da colisão de MOV_ID entre anos.
- As linhas costumam compartilhar o mesmo **`DOC_FISC`** (referência fiscal) —
  preservado na edição (não entra no filtro de agrupamento, pois nem sempre preenchido).
- **Agrupar/ler/excluir composto é ancorado na DATA**:
  `WHERE (MOV_ID=? OR OUTRO_ID=?) AND DATA=?`. (Tentamos data-exata só como filtro e
  depois ano; o correto é a data do grupo, derivada da linha selecionada.)
- Roteamento (FrmLancamentos): um detalhe só abre o editor de composto se existir um
  **mestre no mesmo dia** (`MestreExiste`); senão é tratado como avulso (sem beco-sem-saída).

### Editor de composto (FrmGrupoComposto)

- **Edição DIRETA**: grid com TODAS as linhas do grupo (mestre + detalhes), cada
  célula editável — Débito, Crédito, **Valor** (inclusive o do principal, livre, sem
  agregação automática), Histórico. Header compartilhado: Data, Tipo, Doc. fiscal.
- **Salvar = por RECNO**: `AlterarLancamento` (UPDATE WHERE RECNO()=?) para as
  existentes, `ExcluirLancamento` para removidas, `InserirLancamento` para novas
  (já com `OUTRO_ID` do mestre). **Preserva a estrutura** (não usa delete+reinsert).
- Mostra balanço Débitos/Créditos/Diferença (verde quando zera) — não bloqueia.
- **Máscara de centavos** na coluna Valor (estilo calculadora): cada dígito entra pela
  direita (1→0,01, 12→0,12, 123→1,23, 1234→12,34); backspace remove o último; a 1ª
  tecla recomeça do zero; vírgula/letra ignoradas. `CellEndEdit` reformata N2.
- O editor "principal + contrapartidas" (`FrmLancamentoComposto`) ficou só para
  **incluir** composto novo.

## Armadilhas de WinForms já resolvidas

- **Botão sumindo (a armadilha nº 1 do projeto)**: um `Panel` recém-construído tem a
  largura padrão de **200px** — ele só é dimensionado quando entra em `Controls` do
  form. Filho com `Location` absoluto + `Anchor=Right` adicionado *antes* disso tem a
  âncora fotografada contra esses 200px: a distância até a borda direita fica negativa
  e, quando o painel cresce, o controle vai parar centenas de pixels fora da área
  visível. **Não dá erro nenhum, o botão simplesmente não existe na tela.**
  Solução: botões da direita num
  `FlowLayoutPanel { Dock = Right, FlowDirection = RightToLeft, AutoSize = true }`
  (ele se posiciona sozinho, sem âncora); se algum irmão precisar mesmo esticar
  (`Anchor=Left|Right`, ex.: o campo "Pasta de dados"), criar o painel já com
  `Width = ClientSize.Width` para a âncora ser fotografada contra a largura final.
  O `FlowLayoutPanel` tem de entrar em `Controls` **antes** dos irmãos absolutos:
  em WinForms o índice 0 é o mais à frente na z-order (foi por isso que o `lblAncora`
  do balancete cobria o botão do razão).
  Auditoria de 10/09/2026 (`--auditalayout`) achou o mesmo bug em 5 telas, todas
  corrigidas: `FrmApropriacao`/`FrmImobilizado`/`FrmLancamentos`/`FrmPlacon` (o "..."
  de escolher pasta, mais o "Carregar" do PLACON) e `FrmLancamentoComposto` — este
  último **sem botão Salvar nem Cancelar desde sempre**; só dava para fechar no Esc.
- **`--auditalayout <pastaPng>`**: abre todas as telas, salva um PNG de cada
  (PrintWindow) e lista todo controle cujo retângulo caiu fora do cliente do pai —
  no tamanho padrão, no `MinimumSize` e num tamanho maior. É o guarda-costas da
  armadilha acima; rodar depois de mexer em layout. Ler o **código não basta**: o
  sintoma é silencioso, só a captura/vistoria mostra.
- **`MinimumSize` menor do que o layout**: com controles de posição fixa, o
  `MinimumSize` da janela é um contrato — se o usuário puder encolher a janela
  abaixo da largura de projeto, o controle mais à direita fica cortado (some pela
  borda, sem erro). Regra: **largura mínima = borda direita do controle fixo mais à
  direita + o padding do painel + folga**, e para diálogo de layout fixo o mínimo é a
  própria largura de projeto. Ajustados em 10/09/2026, tudo medido pelo
  `--auditalayout`: `FrmLancamentos` 940→990 (o `cboContab` "Contabilidade" terminava
  em 953), `FrmBalancete` 940→960 (`Calcular`, 926), `FrmExportaAlterData` 960→980
  (`Preparar`, 946), `FrmImportaRelaciona` 900→980 (`Escolher .xlsx…`, 946),
  `FrmGrupoComposto` 720→740 (o rodapé `FlowLayoutPanel` precisa de 714 de cliente e
  empurrava o label do balanço para x=-7) e `FrmLancamentoComposto` 560→656
  (= largura de projeto; `txtPrincipalValor` termina em 615).
- **Edição de célula não salva**: `DataGridView` não comita a célula em edição ao
  clicar no botão. Chamar `EndEdit()`/`CommitEdit()` no início do Salvar.
- Sem aspas `"` dentro de interpolação `$"..."` (LangVersion 7.3) — extrair p/ variável.

## Tarefas futuras (opcionais)

- Reconciliação bancária (~1% final do balancete).
- `FLT_RECI` (recibos + INSS/IR), `FLT_CHEQ` (cheques), se necessário.
- Aplicar a combobox de busca de conta também na contrapartida do composto.
