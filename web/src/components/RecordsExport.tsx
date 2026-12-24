import React, { useMemo, useState } from 'react';
import type { RecordFilter, RecordRow } from '../types';
import { api, ApiError, fmtLocal, fromLocalInput, statusLabel, toLocalInput } from '../api';
import { Modal, useToast, errMsg } from './common';

export function RecordsExport({ defaultFilter, selected, onClose }: { defaultFilter: RecordFilter; selected: RecordRow | null; onClose: () => void }) {
  const toast = useToast();
  const [reportType, setReportType] = useState('日报');
  const [dateFrom, setDateFrom] = useState(defaultFilter.date_from ?? '');
  const [dateTo, setDateTo] = useState(defaultFilter.date_to ?? '');
  const [shiftId, setShiftId] = useState(defaultFilter.shift_id ?? '');
  const [lineId, setLineId] = useState(defaultFilter.line_id ?? '');
  const [status, setStatus] = useState(defaultFilter.status ?? '');
  const [busy, setBusy] = useState(false);
  const [preview, setPreview] = useState<{ total: number; items: RecordRow[] } | null>(null);
  const [error, setError] = useState<string | null>(null);

  const filter = useMemo(() => ({
    date_from: dateFrom || undefined, date_to: dateTo || undefined, shift_id: shiftId || undefined,
    line_id: lineId || undefined, status: status || undefined, page: 1, page_size: 100000, sort_by: 'occurred_start', sort_dir: 'asc'
  }), [dateFrom, dateTo, shiftId, lineId, status]);

  const runPreview = async () => {
    setBusy(true); setError(null);
    try {
      const res = await api.post<{ total: number; items: RecordRow[] }>('/api/admin/reports/preview', { filter });
      setPreview(res);
    } catch (e) { setError(errMsg(e)); } finally { setBusy(false); }
  };

  const doExport = async () => {
    setBusy(true); setError(null);
    try {
      const res = await api.raw('/api/admin/reports', 'POST', { filter, report_type: reportType });
      const blob = await res.blob();
      const cd = res.headers.get('Content-Disposition') ?? '';
      let fileName = `焊装问题台账_${reportType}.xlsx`;
      const m = /filename\*=UTF-8''([^;]+)/i.exec(cd) ?? /filename="?([^";]+)"?/i.exec(cd);
      if (m) { try { fileName = decodeURIComponent(m[1]); } catch { /* keep */ } }
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url; a.download = fileName; a.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 5000);
      toast.push('导出成功，请在浏览器下载目录查看', 'success');
    } catch (e) { setError(errMsg(e)); } finally { setBusy(false); }
  };

  return (
    <Modal
      title="导出报表（Excel .xlsx）"
      onClose={onClose}
      footer={
        <>
          <button className="rbtn" onClick={onClose}>关闭</button>
          <button className="rbtn" onClick={runPreview} disabled={busy}>{busy ? '查询中…' : '预览记录数'}</button>
          <button className="rbtn primary" onClick={doExport} disabled={busy}>{busy ? '导出中…' : '导出 Excel'}</button>
        </>
      }
    >
      {error && <div className="notice error">{error}</div>}
      <div className="notice info">导出内容与当前筛选条件一致，由服务端 ClosedXML 生成，包含“概览 / 线体汇总 / 问题明细 / 交接-未关闭 / 照片索引”工作表。软删除记录默认不计入。</div>
      <div className="field-row">
        <div className="field"><label>报表类型</label>
          <select value={reportType} onChange={(e) => setReportType(e.target.value)}><option>日报</option><option>班报</option><option>线体报表</option></select>
        </div>
        <div className="field"><label>状态</label>
          <select value={status} onChange={(e) => setStatus(e.target.value)}><option value="">全部</option><option value="open">进行中</option><option value="closed">已完成</option></select>
        </div>
      </div>
      <div className="field-row">
        <div className="field"><label>业务日期从</label><input type="date" value={dateFrom} onChange={(e) => setDateFrom(e.target.value)} /></div>
        <div className="field"><label>业务日期到</label><input type="date" value={dateTo} onChange={(e) => setDateTo(e.target.value)} /></div>
      </div>
      <div className="field-row">
        <div className="field"><label>班次 ID（可留空）</label><input type="text" value={shiftId} onChange={(e) => setShiftId(e.target.value)} placeholder="day / night" /></div>
        <div className="field"><label>线体 ID（可留空）</label><input type="text" value={lineId} onChange={(e) => setLineId(e.target.value)} placeholder="line-main" /></div>
      </div>
      {preview && (
        <div className="notice success">当前筛选条件下共 {preview.total} 条记录{preview.total === 0 ? '（导出文件将只含表头与概览）' : ''}。</div>
      )}
      {selected && <div className="small muted">当前选中记录：{selected.stationNameSnapshot ?? selected.id.slice(0, 8)}（导出按筛选条件，不按单条选中）。</div>}
    </Modal>
  );
}
