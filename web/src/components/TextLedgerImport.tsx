import React, { useEffect, useMemo, useState } from 'react';
import { api, fmtLocal, statusLabel } from '../api';
import type { AiProvider } from '../types';
import { Modal, useToast, errMsg } from './common';

type TextImportAction = 'import' | 'imported' | 'skip' | 'invalid' | 'failed';

type TextImportRow = {
  row: number;
  sourceLine: number;
  rawText: string;
  businessDate: string | null;
  shiftId: string | null;
  shiftName: string | null;
  lineId: string;
  lineName: string;
  station: string;
  problem: string;
  analysis: string;
  resolution: string;
  ownershipId: string;
  ownershipName: string | null;
  occurredStart: string | null;
  occurredEnd: string | null;
  status: string;
  operatorLabel: string;
  action: TextImportAction;
  message: string;
};

type TextImportResult = {
  committed: boolean;
  parseMode: string;
  provider: string | null;
  model: string | null;
  runId: string | null;
  businessDate: string;
  operatorLabel: string;
  totalRows: number;
  importable: number;
  imported: number;
  skipped: number;
  invalid: number;
  failed: number;
  warnings: string[];
  rows: TextImportRow[];
};

const ACTION_LABEL: Record<TextImportAction, { text: string; kind: string }> = {
  import: { text: '待导入', kind: 'blue' },
  imported: { text: '已导入', kind: 'closed' },
  skip: { text: '跳过', kind: 'gray' },
  invalid: { text: '校验不通过', kind: 'deleted' },
  failed: { text: '导入失败', kind: 'deleted' },
};

const SAMPLE_TEXT = `后地板白班
RF170APC PX03检测故障 12:42-12:43
RF90 PX02检测故障 13:40-13:41
后地板夜班
RF70_VU01-5.1加紧故障 23:54-23:59（工艺减垫片）
RF60_VU01-PX07检测故障 1:10开始，记录5分钟（板件变形）
主线夜班
MB30左三风车位置检测故障 01:30-01:32`;

function yesterdayLocal() {
  const d = new Date();
  d.setDate(d.getDate() - 1);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

export function TextLedgerImport({ onClose, onImported }: { onClose: () => void; onImported: () => void }) {
  const toast = useToast();
  const [providers, setProviders] = useState<AiProvider[]>([]);
  const [mode, setMode] = useState<'rules' | 'ai'>('rules');
  const [providerId, setProviderId] = useState('');
  const [text, setText] = useState('');
  const [businessDate, setBusinessDate] = useState(yesterdayLocal);
  const [operatorLabel, setOperatorLabel] = useState('');
  const [busy, setBusy] = useState<'preview' | 'commit' | null>(null);
  const [preview, setPreview] = useState<TextImportResult | null>(null);
  const [result, setResult] = useState<TextImportResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [onlyIssues, setOnlyIssues] = useState(false);

  const enabledProviders = useMemo(() => providers.filter((p) => p.enabled), [providers]);

  useEffect(() => {
    api.get<AiProvider[]>('/api/admin/ai/providers')
      .then((list) => {
        setProviders(list);
        if (list.some((p) => p.enabled)) setMode('ai');
      })
      .catch(() => { /* 未配置 AI 服务时继续使用内置规则 */ });
  }, []);

  const invalidatePreview = () => {
    setPreview(null);
    setError(null);
  };

  const run = async (commit: boolean) => {
    if (!text.trim()) {
      setError('请先粘贴故障文本。');
      return;
    }
    setBusy(commit ? 'commit' : 'preview');
    setError(null);
    try {
      const res = await api.post<TextImportResult>('/api/admin/workflows/text-ledger', {
        text,
        business_date: businessDate || undefined,
        operator_label: operatorLabel.trim() || undefined,
        use_ai: mode === 'ai',
        provider_id: mode === 'ai' ? (providerId || undefined) : undefined,
        commit
      });
      if (commit) {
        setResult(res);
        setPreview(null);
        onImported();
        const level = res.failed > 0 || res.invalid > 0 ? 'warn' : 'success';
        toast.push(`文本补录完成：成功 ${res.imported} 条，跳过 ${res.skipped} 条，校验不通过 ${res.invalid} 条，失败 ${res.failed} 条`, level);
      } else {
        setPreview(res);
        setResult(null);
      }
    } catch (e) {
      setError(errMsg(e));
    } finally {
      setBusy(null);
    }
  };

  const shown = result ?? preview;
  const rows = useMemo(() => {
    if (!shown) return [];
    if (!onlyIssues) return shown.rows;
    return shown.rows.filter((r) => r.action === 'skip' || r.action === 'invalid' || r.action === 'failed');
  }, [shown, onlyIssues]);

  const parseModeLabel = (r: TextImportResult) => {
    if (r.parseMode === 'ai') return `AI 解析（${r.provider ?? '—'} / ${r.model ?? '—'}）`;
    return '内置文本规则解析';
  };

  return (
    <Modal
      title="文本补录台账（预设工作流）"
      size="wide"
      onClose={onClose}
      footer={
        <>
          <button className="rbtn" onClick={onClose}>{result ? '完成' : '关闭'}</button>
          {!result && (
            <button className="rbtn" onClick={() => run(false)} disabled={busy !== null || !text.trim()}>
              {busy === 'preview' ? '解析中…' : '解析预览'}
            </button>
          )}
          {!result && (
            <button
              className="rbtn primary"
              onClick={() => run(true)}
              disabled={busy !== null || !preview || preview.importable === 0}
            >
              {busy === 'commit' ? '导入中…' : `确认导入${preview ? `（${preview.importable} 条）` : ''}`}
            </button>
          )}
        </>
      }
    >
      {error && <div className="notice error">{error}</div>}
      <div className="notice info">
        把现场文本式故障简报直接粘贴到下面，服务端解析为台账记录；先预览，确认后才写入。<br />
        格式示例：分组标题行 <code>后地板白班</code> / <code>主线夜班</code>；明细行 <code>RF170APC PX03检测故障 12:42-12:43</code>；
        括号备注写原因/分析（如 <code>板件变形</code>）或处理措施（如 <code>工艺减垫片</code>），也可写 <code>分析：…</code> / <code>处理：…</code> / <code>归属：机械故障</code>；
        时间支持 <code>HH:mm-HH:mm</code> 或 <code>1:10开始，记录5分钟</code>。<br />
        业务日期默认昨天；凌晨时间按班次规则归前一业务日夜班；台账已有（同一线体、同一发生时间）或文本内重复的记录自动跳过。
        AI 解析会把文本发送到所选 AI 服务商；未配置或调用失败时自动回退内置文本规则解析。
      </div>

      <div className="field">
        <label>故障简报文本</label>
        <textarea
          rows={9}
          style={{ width: '100%', fontFamily: 'inherit' }}
          placeholder={SAMPLE_TEXT}
          value={text}
          disabled={busy !== null}
          onChange={(e) => { setText(e.target.value); invalidatePreview(); }}
        />
      </div>

      <div className="toolbar-row">
        <label>业务日期
          <input type="date" value={businessDate} disabled={busy !== null}
            onChange={(e) => { setBusinessDate(e.target.value); invalidatePreview(); }} />
        </label>
        <label>记录人
          <input type="text" value={operatorLabel} placeholder="如：张磊（默认“文本补录”）" disabled={busy !== null}
            onChange={(e) => { setOperatorLabel(e.target.value); invalidatePreview(); }} />
        </label>
        <label>解析方式
          <select value={mode} disabled={busy !== null}
            onChange={(e) => { setMode(e.target.value as 'rules' | 'ai'); invalidatePreview(); }}>
            <option value="rules">内置文本规则（不调用 AI）</option>
            <option value="ai">AI 解析（优先使用已配置的 AI 服务）</option>
          </select>
        </label>
        {mode === 'ai' && (
          <label>AI 服务
            <select value={providerId} disabled={busy !== null}
              onChange={(e) => { setProviderId(e.target.value); invalidatePreview(); }}>
              <option value="">默认（第一个启用的配置）</option>
              {enabledProviders.map((p) => <option key={p.id} value={p.id}>{p.display_name}（{p.model}）</option>)}
            </select>
          </label>
        )}
      </div>
      {mode === 'ai' && enabledProviders.length === 0 && (
        <div className="small muted mb8">尚未配置或启用 AI 服务，本次会自动使用内置文本规则解析。</div>
      )}

      {busy === 'preview' && <div className="notice info">正在解析文本，请稍候…</div>}

      {shown && (
        <>
          {result ? (
            <div className={`notice ${result.failed > 0 || result.invalid > 0 ? 'warn' : 'success'}`}>
              导入完成：共 {result.totalRows} 条，成功 <b>{result.imported}</b> 条，跳过 {result.skipped} 条，校验不通过 {result.invalid} 条，失败 {result.failed} 条。
            </div>
          ) : (
            <div className={`notice ${shown.importable === 0 ? 'warn' : 'success'}`}>
              解析预览：共 {shown.totalRows} 条，可导入 <b>{shown.importable}</b> 条，已存在/重复跳过 {shown.skipped} 条，校验不通过 {shown.invalid} 条。
              {shown.importable === 0 ? '（没有可导入的新记录）' : '（确认后才会写入服务器）'}
            </div>
          )}
          <div className="small muted mb8">
            解析方式：{parseModeLabel(shown)} · 业务日期默认：{shown.businessDate} · 记录人默认：{shown.operatorLabel}
            {shown.runId ? ` · AI 运行编号：${shown.runId.slice(0, 8)}` : ''}
          </div>
          {shown.warnings.length > 0 && (
            <div className="notice warn">
              {shown.warnings.map((w, i) => <div key={i}>{w}</div>)}
            </div>
          )}
          <div className="toolbar-row">
            <label className="small gap8">
              <input type="checkbox" checked={onlyIssues} onChange={(e) => setOnlyIssues(e.target.checked)} />
              只看跳过 / 校验不通过 / 失败的行
            </label>
            <span className="small muted">共显示 {rows.length} / {shown.rows.length} 行</span>
          </div>
          <table className="data-table">
            <thead>
              <tr>
                <th>#</th><th>结果</th><th>业务日期 / 班次</th><th>线体</th><th>工位</th><th>问题</th>
                <th>发生时间</th><th>状态</th><th>归属</th><th>记录人</th><th>分析 / 处理</th><th>说明</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => {
                const a = ACTION_LABEL[r.action] ?? { text: r.action, kind: 'gray' };
                return (
                  <tr key={`${r.row}-${r.sourceLine}`}>
                    <td>{r.row}</td>
                    <td><span className={`badge ${a.kind}`}>{a.text}</span></td>
                    <td>{r.businessDate || '—'} {r.shiftName ? `/ ${r.shiftName}` : ''}</td>
                    <td>{r.lineName || '—'}</td>
                    <td>{r.station || '—'}</td>
                    <td style={{ maxWidth: 260 }}>{r.problem || '—'}</td>
                    <td style={{ whiteSpace: 'nowrap' }}>
                      {r.occurredStart ? fmtLocal(r.occurredStart) : '—'}
                      {r.occurredEnd && <div className="small muted">至 {fmtLocal(r.occurredEnd)}</div>}
                    </td>
                    <td>{statusLabel(r.status)}</td>
                    <td>{r.ownershipName || '—'}</td>
                    <td>{r.operatorLabel || '—'}</td>
                    <td style={{ maxWidth: 220 }}>
                      {r.analysis && <div>分析：{r.analysis}</div>}
                      {r.resolution && <div>处理：{r.resolution}</div>}
                      {!r.analysis && !r.resolution && '—'}
                    </td>
                    <td style={{ maxWidth: 320 }}>{r.message || '—'}</td>
                  </tr>
                );
              })}
              {rows.length === 0 && (
                <tr><td colSpan={12} className="muted">没有可显示的行</td></tr>
              )}
            </tbody>
          </table>
        </>
      )}

      {!shown && busy === null && (
        <div className="small muted">
          粘贴文本后可先点“解析预览”检查识别结果与重复跳过情况；此时不会写入服务器，确认无误再点“确认导入”。
        </div>
      )}
    </Modal>
  );
}
