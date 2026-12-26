import React, { useEffect, useMemo, useState } from 'react';
import type { MasterData, RecordFilter, RecordRow } from '../types';
import { api, ApiError, fmtLocal, fromLocalInput, statusLabel, toLocalInput } from '../api';
import { Modal, useToast, errMsg } from './common';

export function RecordsExport({ defaultFilter, selected, onClose }: { defaultFilter: RecordFilter; selected: RecordRow | null; onClose: () => void }) {
  const toast = useToast();
  const [template, setTemplate] = useState<'standard' | 'fault'>('standard');
  const [splitByLine, setSplitByLine] = useState(false);
  const [reportType, setReportType] = useState('日报');
  const [dateFrom, setDateFrom] = useState(defaultFilter.date_from ?? '');
  const [dateTo, setDateTo] = useState(defaultFilter.date_to ?? '');
  const [shiftId, setShiftId] = useState(defaultFilter.shift_id ?? '');
  const [lineId, setLineId] = useState(defaultFilter.line_id ?? '');
  const [status, setStatus] = useState(defaultFilter.status ?? '');
  const [master, setMaster] = useState<MasterData | null>(null);
  const [busy, setBusy] = useState(false);
  const [preview, setPreview] = useState<{ total: number; items: RecordRow[] } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const isFault = template === 'fault';

  useEffect(() => {
    api.get<MasterData>('/api/admin/master-data').then(setMaster).catch(() => { /* 主数据加载失败时退化为仅“全部” */ });
  }, []);

  const filter = useMemo(() => ({
    date_from: dateFrom || undefined, date_to: dateTo || undefined, shift_id: shiftId || undefined,
    line_id: lineId || undefined, status: status || undefined, page: 1, page_size: 100000, sort_by: 'occurred_start', sort_dir: 'asc'
  }), [dateFrom, dateTo, shiftId, lineId, status]);

  const safeName = (s: string) => s.replace(/[\\/:*?"<>|]/g, '_');
  const dateFromLabel = dateFrom || '不限';
  const dateToLabel = dateTo || '不限';
  const shiftLabel = shiftId ? (master?.shifts.find((s) => s.id === shiftId)?.name ?? shiftId) : '全部班次';
  const lineLabel = lineId ? (master?.lines.find((l) => l.id === lineId)?.name ?? lineId) : '全部线体';
  const zipByLine = isFault && splitByLine && !lineId;
  const fileNamePreview = !isFault
    ? `焊装问题台账_${dateFromLabel}_${dateToLabel}_${shiftLabel}_${lineLabel}.xlsx`
    : zipByLine
      ? `故障记录汇报表_按线体_${dateFromLabel}_${dateToLabel}.zip`
      : `故障记录汇报表_${safeName(lineLabel)}_${dateFromLabel}_${dateToLabel}.xlsx`;
  const nameRule = !isFault
    ? '焊装问题台账_{业务日期起}_{业务日期止}_{班次}_{线体}.xlsx'
    : zipByLine
      ? '每条线体：故障记录汇报表_{线体}_{业务日期起}_{业务日期止}.xlsx（仅一条线体有数据时直接输出该 .xlsx）；多条线体打包：故障记录汇报表_按线体_{业务日期起}_{业务日期止}.zip'
      : '故障记录汇报表_{线体}_{业务日期起}_{业务日期止}.xlsx（按筛选线体命名；未选线体时为“全部线体”）';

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
      const res = await api.raw('/api/admin/reports', 'POST', {
        filter,
        report_type: reportType,
        template: isFault ? 'fault' : 'standard',
        split_by_line: isFault && splitByLine
      });
      const blob = await res.blob();
      const cd = res.headers.get('Content-Disposition') ?? '';
      let fileName = isFault ? `故障记录汇报表_${reportType}.xlsx` : `焊装问题台账_${reportType}.xlsx`;
      const m = /filename\*=UTF-8''([^;]+)/i.exec(cd) ?? /filename="?([^";]+)"?/i.exec(cd);
      if (m) { try { fileName = decodeURIComponent(m[1]); } catch { /* keep */ } }
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url; a.download = fileName; a.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 5000);
      toast.push(isFault && splitByLine ? '导出成功（按线体打包为 zip），请在浏览器下载目录查看' : '导出成功，请在浏览器下载目录查看', 'success');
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
      <div className="notice info">
        {isFault
          ? '使用「故障记录汇报表」模板：固定按业务日期/班次分页（每天每班一页），自动生成故障分类统计与开动率，列含 区域/故障现象/处理方法/原因描述/频次/影响时间/状态/类别/备注。软删除记录不计入。'
          : '导出内容与当前筛选条件一致，由服务端 ClosedXML 生成，包含“概览 / 线体汇总 / 问题明细 / 交接-未关闭 / 照片索引”工作表。软删除记录默认不计入。'}
      </div>
      <div className="field-row">
        <div className="field"><label>导出模板</label>
          <select value={template} onChange={(e) => setTemplate(e.target.value as 'standard' | 'fault')}>
            <option value="standard">标准台账报表（概览/汇总/明细）</option>
            <option value="fault">故障记录汇报表（按天分页模板）</option>
          </select>
        </div>
        {!isFault && (
          <div className="field"><label>报表类型</label>
            <select value={reportType} onChange={(e) => setReportType(e.target.value)}><option>日报</option><option>班报</option><option>线体报表</option></select>
          </div>
        )}
      </div>
      {isFault && (
        <div className="field-row">
          <div className="field">
            <label>分页 / 分文件</label>
            <label className="small gap8">
              <input type="checkbox" checked disabled />
              按天分页（每天/每班一页，模板必需）
            </label>
            <label className="small gap8" style={{ marginLeft: 16 }}>
              <input type="checkbox" checked={splitByLine} onChange={(e) => setSplitByLine(e.target.checked)} />
              按线体分文件（每条线体单独一个 Excel，多条线体时打包为 zip）
            </label>
          </div>
        </div>
      )}
      {isFault && splitByLine && (
        <div className="notice info">
          {lineId
            ? '已筛选线体：将只导出该线体的单个 Excel 文件。'
            : '未筛选线体：将按线体分别生成 Excel 并打包为 zip；不勾选则所有线体导出为一张按天分页的总表。'}
        </div>
      )}
      <div className="field-row">
        <div className="field"><label>业务日期从</label><input type="date" value={dateFrom} onChange={(e) => setDateFrom(e.target.value)} /></div>
        <div className="field"><label>业务日期到</label><input type="date" value={dateTo} onChange={(e) => setDateTo(e.target.value)} /></div>
      </div>
      <div className="field-row">
        <div className="field"><label>班次</label>
          <select value={shiftId} onChange={(e) => setShiftId(e.target.value)}>
            <option value="">全部班次</option>
            {(master?.shifts ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </div>
        <div className="field"><label>线体</label>
          <select value={lineId} onChange={(e) => setLineId(e.target.value)}>
            <option value="">全部线体</option>
            {(master?.lines ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
          </select>
        </div>
      </div>
      <div className="field-row">
        <div className="field"><label>状态</label>
          <select value={status} onChange={(e) => setStatus(e.target.value)}><option value="">全部</option><option value="open">进行中</option><option value="closed">已完成</option></select>
        </div>
      </div>
      <div className="notice info">
        <div><b>导出文件名预览：</b><code>{fileNamePreview}</code></div>
        <div className="small" style={{ marginTop: 4 }}>命名规则：{nameRule}</div>
        <div className="small" style={{ marginTop: 2 }}>占位说明：业务日期未选择时为“不限”；班次未选择时为“全部班次”；线体未选择时为“全部线体”。</div>
      </div>
      {preview && (
        <div className="notice success">当前筛选条件下共 {preview.total} 条记录{preview.total === 0 ? (isFault ? '（导出文件将只含空白模板页）' : '（导出文件将只含表头与概览）') : ''}。</div>
      )}
      {selected && <div className="small muted">当前选中记录：{selected.stationNameSnapshot ?? selected.id.slice(0, 8)}（导出按筛选条件，不按单条选中）。</div>}
    </Modal>
  );
}
