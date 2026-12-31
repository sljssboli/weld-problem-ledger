import React, { useMemo, useState } from 'react';
import { api, fmtLocal } from '../api';
import { Modal, useToast, errMsg } from './common';

type ImportAction = 'import' | 'imported' | 'skip' | 'invalid' | 'failed';

type ImportRow = {
  row: number;
  id: string;
  problem: string;
  station: string;
  lineName: string;
  occurredStart: string;
  occurredEnd: string | null;
  status: string;
  operatorLabel: string;
  uploadStatus: string;
  photoCount: number;
  action: ImportAction;
  message: string;
};

type ImportResult = {
  committed: boolean;
  fileName: string;
  deviceName: string;
  exportedAt: string;
  filter: string;
  totalRows: number;
  importable: number;
  imported: number;
  skipped: number;
  invalid: number;
  failed: number;
  photoCount: number;
  rows: ImportRow[];
};

const ACTION_LABEL: Record<ImportAction, { text: string; kind: string }> = {
  import: { text: '待导入', kind: 'blue' },
  imported: { text: '已导入', kind: 'closed' },
  skip: { text: '跳过', kind: 'gray' },
  invalid: { text: '校验不通过', kind: 'deleted' },
  failed: { text: '导入失败', kind: 'deleted' },
};

export function PhoneExportImport({ onClose, onImported }: { onClose: () => void; onImported: () => void }) {
  const toast = useToast();
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [preview, setPreview] = useState<ImportResult | null>(null);
  const [result, setResult] = useState<ImportResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [onlyIssues, setOnlyIssues] = useState(false);

  const run = async (commit: boolean, f: File | null = file) => {
    if (!f) return;
    setBusy(true);
    setError(null);
    try {
      const qs = `commit=${commit ? 'true' : 'false'}&file_name=${encodeURIComponent(f.name)}`;
      const res = await api.raw(`/api/admin/import/phone-export?${qs}`, 'POST', f);
      const data = (await res.json()) as ImportResult;
      if (commit) {
        setResult(data);
        setPreview(null);
        onImported();
        const noted = data.rows.filter((r) => r.action === 'imported' && r.message.trim().length > 0).length;
        const level = data.failed > 0 || data.invalid > 0 || noted > 0 ? 'warn' : 'success';
        toast.push(`导入完成：成功 ${data.imported} 条${noted > 0 ? `（其中 ${noted} 条带注意提示，见「说明」列）` : ''}，跳过 ${data.skipped} 条，校验不通过 ${data.invalid} 条，失败 ${data.failed} 条`, level);
      } else {
        setPreview(data);
        setResult(null);
      }
    } catch (e) {
      setError(errMsg(e));
    } finally {
      setBusy(false);
    }
  };

  const onPick = (f: File | null) => {
    setFile(f);
    setPreview(null);
    setResult(null);
    setError(null);
    if (f) void run(false, f);
  };

  const shown = result ?? preview;
  const hasNote = (r: ImportRow) => r.message.trim().length > 0;
  const rows = useMemo(() => {
    if (!shown) return [];
    if (!onlyIssues) return shown.rows;
    // 已导入/待导入但带告警提示的行（如归属为空需补填）也算「有问题」，只按 action 过滤会把它们漏掉
    return shown.rows.filter((r) => r.action === 'skip' || r.action === 'invalid' || r.action === 'failed' || hasNote(r));
  }, [shown, onlyIssues]);
  const notedCount = useMemo(
    () => (shown ? shown.rows.filter((r) => (r.action === 'import' || r.action === 'imported') && hasNote(r)).length : 0),
    [shown]
  );

  return (
    <Modal
      title="导入手机导出台账（zip）"
      size="wide"
      onClose={onClose}
      footer={
        <>
          <button className="rbtn" onClick={onClose}>{result ? '完成' : '关闭'}</button>
          {preview && !result && (
            <button className="rbtn" onClick={() => run(false)} disabled={busy || !file}>重新校验</button>
          )}
          {!result && (
            <button
              className="rbtn primary"
              onClick={() => run(true)}
              disabled={busy || !preview || preview.importable === 0}
            >
              {busy ? '处理中…' : `确认导入${preview ? `（${preview.importable} 条）` : ''}`}
            </button>
          )}
        </>
      }
    >
      {error && <div className="notice error">{error}</div>}
      <div className="notice info">
        用于现场人员提前下班、无法当面交接或当面用手机上传时：让其在手机端「更多 → 导出本机台账（zip）」生成压缩包，经微信 / 飞书发到本机，
        在这里选择该 zip 直接导入服务器。<br />
        只导入服务器还不存在的记录（按记录ID判重：已同步、已导入、已删除的都跳过）；业务日期/班次由服务器按发生开始时间重算；草稿记录不导入；重复导入同一个包不会产生重复记录。
      </div>

      <div className="field-row">
        <div className="field">
          <label>手机导出的 zip 文件</label>
          <input
            type="file"
            accept=".zip,application/zip"
            disabled={busy}
            onChange={(e) => { onPick(e.target.files?.[0] ?? null); e.target.value = ''; }}
          />
          {file && <div className="small muted" style={{ marginTop: 4 }}>已选择：{file.name}（{(file.size / 1024).toFixed(0)} KB）</div>}
        </div>
      </div>

      {busy && <div className="notice info">{preview ? '正在导入，请稍候…' : '正在解析与校验压缩包，请稍候…'}</div>}

      {shown && (
        <>
          {result ? (
            <div className={`notice ${result.failed > 0 || result.invalid > 0 || notedCount > 0 ? 'warn' : 'success'}`}>
              导入完成：共 {result.totalRows} 条，成功 <b>{result.imported}</b> 条，跳过 {result.skipped} 条，校验不通过 {result.invalid} 条，失败 {result.failed} 条；照片 {result.photoCount} 张。
              {notedCount > 0 && (
                <><br /><b>注意：</b>其中 {notedCount} 条带有提示（如问题归属为空需在台账中补填、线体未匹配、照片缺失等），请核对下方「说明」列后到台账中补填。</>
              )}
            </div>
          ) : (
            <div className={`notice ${shown.importable === 0 || notedCount > 0 ? 'warn' : 'success'}`}>
              解析预览：共 {shown.totalRows} 条，可导入 <b>{shown.importable}</b> 条，已存在/草稿跳过 {shown.skipped} 条，校验不通过 {shown.invalid} 条；照片 {shown.photoCount} 张。
              {shown.importable === 0 ? '（没有可导入的新记录）' : '（确认后才会写入服务器）'}
              {notedCount > 0 && (
                <><br /><b>注意：</b>{notedCount} 条可导入记录带有提示（如问题归属为空需补填、线体未匹配、照片缺失等），导入后请在台账中处理。</>
              )}
            </div>
          )}
          <div className="small muted mb8">
            导出设备：{shown.deviceName || '—'} · 导出时间：{shown.exportedAt || '—'} · 筛选条件：{shown.filter || '—'}
          </div>
          <div className="toolbar-row">
            <label className="small gap8">
              <input type="checkbox" checked={onlyIssues} onChange={(e) => setOnlyIssues(e.target.checked)} />
              只看跳过 / 校验不通过 / 失败 / 带提示的行
            </label>
            <span className="small muted">共显示 {rows.length} / {shown.rows.length} 行</span>
          </div>
          <table className="data-table">
            <thead>
              <tr>
                <th>#</th><th>结果</th><th>发生时间</th><th>线体</th><th>工位</th><th>状态</th>
                <th>问题</th><th>照片</th><th>说明</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => {
                const a = ACTION_LABEL[r.action] ?? { text: r.action, kind: 'gray' };
                return (
                  <tr key={`${r.row}-${r.id}`}>
                    <td>{r.row}</td>
                    <td><span className={`badge ${a.kind}`}>{a.text}</span></td>
                    <td>{fmtLocal(r.occurredStart)}</td>
                    <td>{r.lineName || '—'}</td>
                    <td>{r.station || '—'}</td>
                    <td>{r.status || '—'}</td>
                    <td style={{ maxWidth: 280 }}>{r.problem || '—'}</td>
                    <td>{r.photoCount}</td>
                    <td style={{ maxWidth: 320 }}>{r.message}</td>
                  </tr>
                );
              })}
              {rows.length === 0 && (
                <tr><td colSpan={9} className="muted">没有可显示的行</td></tr>
              )}
            </tbody>
          </table>
        </>
      )}

      {!shown && !busy && (
        <div className="small muted">
          选择 zip 后会自动解析并预览可导入的记录；此时不会写入服务器，确认无误后再点“确认导入”。
        </div>
      )}
    </Modal>
  );
}
