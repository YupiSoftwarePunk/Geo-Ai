import { useId } from "react";
import type { SamplingCell, SamplingResult } from "../api/samplingAnalysis";
import { MessageSources } from "./MessageSources";

function coordinates(cell: SamplingCell) {
  return `${cell.sheet ? `Лист «${cell.sheet}»` : `Таблица ${cell.tableId}`}, строка ${cell.row}, столбец ${cell.column}`;
}

export function SamplingAnalysisResult({ result, fileName }: { result: SamplingResult; fileName: string }) {
  const prefix = useId();
  const { comparison, intervalUnit, valueUnit } = result;
  const origin = result.groupCells[0];
  const key = (cell: SamplingCell) => `${cell.row}-${cell.column}`;
  const cells = new Map<string, SamplingCell>();
  const cite = (cell: SamplingCell) => {
    cells.set(key(cell), cell);
    return <a href={`#${prefix}-${key(cell)}`} className="underline">{coordinates(cell)}</a>;
  };
  const query = new URLSearchParams({ contentHash: origin.contentHash, extractionKey: result.extractionKey ?? "none" });

  return <section aria-label="Результат анализа таблицы" className="grid min-w-0 gap-4 rounded-lg border border-(--input-border) p-4 text-sm [overflow-wrap:anywhere]">
    <h3 className="text-lg font-semibold">Результат программного анализа</h3>
    <p>{fileName} · Группа {result.groupValue} · {cite(origin)}</p>
    <div>
      <h4 className="font-semibold">Метод расчёта</h4>
      <p>{result.method}</p>
    </div>
    <div>
      <h4 className="font-semibold">Сравнение значений</h4>
      {comparison ? <>
        <p>Первое значение {comparison.first} {valueUnit} · {cite(comparison.firstCell)}</p>
        <p>Последнее значение {comparison.last} {valueUnit} · {cite(comparison.lastCell)}</p>
        <p className="font-semibold">Разность {comparison.difference} {valueUnit}</p>
      </> : <p>Недостаточно непустых значений для сравнения. Требуются как минимум два значения.</p>}
    </div>
    <div>
      <h4 className="font-semibold">Пропуски интервалов</h4>
      {result.gaps.length ? <ul className="list-inside list-disc">{result.gaps.map(gap => <li key={key(gap.nextStart)}>
        От {gap.from} до {gap.to} {intervalUnit}, длина {gap.length} {intervalUnit} · {cite(gap.previousEnd)} → {cite(gap.nextStart)}
      </li>)}</ul> : <p>В выбранных строках пропусков интервалов нет.</p>}
    </div>
    <div>
      <h4 className="font-semibold">Пропущенные значения</h4>
      {result.missingValues.length ? <ul className="list-inside list-disc">{result.missingValues.map(({ cell }) =>
        <li key={key(cell)}>{cite(cell)}</li>)}</ul> : <p>В выбранных строках пропущенных значений нет.</p>}
    </div>
    <div>
      <h4 className="font-semibold">Отклонения от порогов</h4>
      {result.anomalyMinimum !== null && <p>Нижний порог {result.anomalyMinimum} {valueUnit}</p>}
      {result.anomalyMaximum !== null && <p>Верхний порог {result.anomalyMaximum} {valueUnit}</p>}
      {result.anomalies.length ? <ul className="list-inside list-disc">{result.anomalies.map(anomaly => <li key={key(anomaly.cell)}>
        {anomaly.value} {valueUnit} · {anomaly.criterion === "below_minimum" ? "ниже нижнего порога" : "выше верхнего порога"} · {cite(anomaly.cell)}
      </li>)}</ul> : <p>В выбранных строках отклонений от порогов нет.</p>}
    </div>
    {result.sequenceBreaks.length > 0 && <div>
      <h4 className="font-semibold">Нарушения последовательности</h4>
      <ul className="list-inside list-disc">{result.sequenceBreaks.map(item => <li key={key(item.nextCell)}>
        {item.previous} → {item.next}, ожидаемый шаг {item.expectedStep} · {cite(item.previousCell)} → {cite(item.nextCell)}
      </li>)}</ul>
    </div>}
    <div>
      <h4 className="font-semibold">Ограничения</h4>
      <ul className="list-inside list-disc">{result.constraints.map((constraint, index) => <li key={index}>{constraint}</li>)}</ul>
    </div>
    <div>
      <h4 className="font-semibold">Исходные ячейки</h4>
      <ul className="grid gap-1">{[...cells].map(([id, cell]) => <li key={id} id={`${prefix}-${id}`} tabIndex={-1}
        className="rounded px-1 target:bg-(--terracotta-soft)">
        {coordinates(cell)} · {cell.rawValue?.trim() ? <code>{cell.rawValue}</code> : "Нет значения"}
      </li>)}</ul>
      <p>Версия содержимого (SHA-256) <code>{origin.contentHash}</code></p>
    </div>
    <MessageSources links={[{ documentId: origin.documentId, fileName,
      downloadUrl: `/api/documents/${origin.documentId}/download?${query}` }]}
      names={[]} usedDocuments={false} documentsSearched={0} />
  </section>;
}
