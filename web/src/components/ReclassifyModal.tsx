import React, { useState } from 'react';
import type { MasterData, RecordRow } from '../types';
import { api } from '../api';
import { Modal, useToast, errMsg } from './common';

export function ReclassifyModal({ row, master, onClose, onDone }: { row: RecordRow; master: MasterData | null; onClose: () => void; onDone: (row: RecordRow) => void }) {
  const toast = useToast();
  const [businessDate, setBusinessDate] = useState(row.businessDate ?? '');
  const [shiftId, setShiftId] = useState(row.shiftId ?? '');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async () => {
    if (!reason.trim()) { setError('重新归类必须填写原因。'); return; }
    setBusy(true); setError(null);
    try {
      const updated = await api.post<RecordRow>(`/api/admin/records/${row.id}/reclassify`, { business_date: businessDate, shift_id: shiftId, reason: reason.trim() });
      toast.push('已重新归类并写入审计', 'success');
      onDone(updated);
    } catch (e) { setError(errMsg(e)); } finally { setBusy(false); }
  };

  return (
    <Modal
      title="人工重新归类"
      size="narrow"
      onClose={onClose}
      footer={<><button className="rbtn" onClick={onClose}>取消</button><button className="rbtn primary" onClick={submit} disabled={busy}>{busy ? '保存中…' : '确认重新归类'}</button></>}
    >
      {error && <div className="notice error">{error}</div>}
      <div className="notice warn">重新归类只修改本条记录的业务日期/班次，不会按新规则批量重算历史记录；操作会写入审计日志并标记“重新归类”。</div>
      <div className="field"><label>记录</label><input type="text" value={`${row.lineName ?? row.lineNameSnapshot ?? ''} ${row.stationName ?? row.stationNameSnapshot ?? ''} · ${row.id.slice(0, 8)}`} readOnly /></div>
      <div className="field"><label>业务日期</label><input type="date" value={businessDate} onChange={(e) => setBusinessDate(e.target.value)} /></div>
      <div className="field"><label>班次</label>
        <select value={shiftId} onChange={(e) => setShiftId(e.target.value)}>
          <option value="">请选择班次</option>
          {(master?.shifts ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
        </select>
      </div>
      <div className="field"><label>原因 *</label>
        <textarea value={reason} onChange={(e) => setReason(e.target.value)} rows={3} placeholder="例如：规则换版后人工核对，按实际发生归属更正。" />
      </div>
    </Modal>
  );
}
