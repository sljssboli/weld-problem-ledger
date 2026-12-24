import React, { useEffect, useState } from 'react';
import type { Line, MasterData, OwnershipOption, Shift, ShiftRuleSet, ShiftSegment, Station } from '../types';
import { api, hhmmToMinutes, minutesToHHMM } from '../api';
import { Modal, useToast, errMsg } from './common';

export function MasterDataModal({ onClose, onSaved }: { onClose: () => void; onSaved: () => void }) {
  const toast = useToast();
  const [data, setData] = useState<MasterData | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [newLine, setNewLine] = useState({ code: '', name: '' });
  const [newStation, setNewStation] = useState({ lineId: '', code: '', name: '' });
  const [newShift, setNewShift] = useState({ code: '', name: '' });
  const [newOwnership, setNewOwnership] = useState({ code: '', name: '' });
  const [newRule, setNewRule] = useState({ id: '', name: '', effectiveFrom: '' });
  const [ruleEdits, setRuleEdits] = useState<Record<string, string[][]>>({});

  const load = async () => {
    try { setData(await api.get<MasterData>('/api/admin/master-data')); } catch (e) { setError(errMsg(e)); }
  };
  useEffect(() => { load(); }, []);

  if (!data) {
    return (
      <Modal title="主数据配置" size="wide" onClose={onClose} footer={<button className="rbtn" onClick={onClose}>关闭</button>}>
        {error ? <div className="notice error">{error}</div> : <div className="muted">加载中…</div>}
      </Modal>
    );
  }

  const saveAll = async (next: MasterData) => {
    setBusy(true); setError(null);
    try {
      const payload = {
        lines: next.lines.map((l) => ({ id: l.id, code: l.code, name: l.name, sort_order: l.sortOrder, active: l.active })),
        stations: next.stations.map((s) => ({ id: s.id, line_id: s.lineId, code: s.code, name: s.name, sort_order: s.sortOrder, active: s.active })),
        shifts: next.shifts.map((s) => ({ id: s.id, code: s.code, name: s.name, sort_order: s.sortOrder, active: s.active })),
        ownership_options: (next.ownership_options ?? []).map((o) => ({ id: o.id, code: o.code, name: o.name, sort_order: o.sortOrder, active: o.active })),
        shift_rule_sets: next.shift_rule_sets.map((rs) => ({
          id: rs.id,
          name: rs.name,
          effective_from: rs.effectiveFrom,
          effective_to: rs.effectiveTo,
          segments: (ruleEdits[rs.id] ? ruleEdits[rs.id].map(([shiftId, start, end]) => {
            const s = hhmmToMinutes(start); const e = hhmmToMinutes(end);
            if (s === null || e === null) throw new Error(`班次段 ${start}-${end} 时间格式应为 HH:mm`);
            return { shift_id: shiftId, start_minute: s, end_minute: e === 0 ? 0 : e, wraps: s > e };
          }) : rs.segments.map((g) => ({ shift_id: g.shiftId, start_minute: g.startMinute, end_minute: g.endMinute, wraps: g.wraps })))
        }))
      };
      const saved = await api.put<MasterData & { config_version: number }>('/api/admin/master-data', payload);
      setData({ config_version: saved.config_version, lines: saved.lines as unknown as Line[], stations: saved.stations as unknown as Station[], shifts: saved.shifts as unknown as Shift[], ownership_options: next.ownership_options ?? [], shift_rule_sets: saved.shift_rule_sets as unknown as ShiftRuleSet[] });
      setRuleEdits({});
      toast.push('主数据已保存，配置版本号已递增', 'success');
      onSaved();
      load();
    } catch (e) { setError(errMsg(e)); } finally { setBusy(false); }
  };

  const toggleActive = (kind: 'lines' | 'stations' | 'shifts' | 'ownership_options', id: string) => {
    const list = (data[kind] ?? []).map((x: any) => (x.id === id ? { ...x, active: !x.active } : x));
    setData({ ...data, [kind]: list } as MasterData);
  };

  const addOwnership = () => {
    if (!newOwnership.code.trim() || !newOwnership.name.trim()) { setError('问题归属编号和名称不能为空'); return; }
    const list = data.ownership_options ?? [];
    setData({ ...data, ownership_options: [...list, { id: 'own-' + Math.random().toString(36).slice(2, 10), code: newOwnership.code.trim(), name: newOwnership.name.trim(), sortOrder: list.length + 1, active: true }] });
    setNewOwnership({ code: '', name: '' });
  };

  const addLine = () => {
    if (!newLine.code.trim() || !newLine.name.trim()) { setError('线体编号和名称不能为空'); return; }
    setData({ ...data, lines: [...data.lines, { id: 'line-' + Math.random().toString(36).slice(2, 10), code: newLine.code.trim(), name: newLine.name.trim(), sortOrder: data.lines.length + 1, active: true }] });
    setNewLine({ code: '', name: '' });
  };

  const addStation = () => {
    if (!newStation.lineId || !newStation.code.trim() || !newStation.name.trim()) { setError('请选择线体并填写工位编号和名称'); return; }
    setData({ ...data, stations: [...data.stations, { id: 'station-' + Math.random().toString(36).slice(2, 10), lineId: newStation.lineId, code: newStation.code.trim(), name: newStation.name.trim(), sortOrder: data.stations.filter((s) => s.lineId === newStation.lineId).length + 1, active: true }] });
    setNewStation({ lineId: newStation.lineId, code: '', name: '' });
  };

  const addShift = () => {
    if (!newShift.code.trim() || !newShift.name.trim()) { setError('班次编号和名称不能为空'); return; }
    setData({ ...data, shifts: [...data.shifts, { id: 'shift-' + Math.random().toString(36).slice(2, 10), code: newShift.code.trim(), name: newShift.name.trim(), sortOrder: data.shifts.length + 1, active: true }] });
    setNewShift({ code: '', name: '' });
  };

  const initRule = (rs: ShiftRuleSet) => {
    const rows = rs.segments.map((g) => [g.shiftId, minutesToHHMM(g.startMinute), g.endMinute === 0 ? '24:00' : minutesToHHMM(g.endMinute)]);
    setRuleEdits((prev) => ({ ...prev, [rs.id]: rows }));
  };

  const addRule = () => {
    if (!newRule.id.trim() || !newRule.name.trim() || !newRule.effectiveFrom) { setError('请填写规则集 ID、名称和生效日期'); return; }
    if (data.shift_rule_sets.some((r) => r.id === newRule.id.trim())) { setError('规则集 ID 已存在'); return; }
    const rs: ShiftRuleSet = { id: newRule.id.trim(), name: newRule.name.trim(), effectiveFrom: newRule.effectiveFrom, effectiveTo: null, segments: [] };
    setData({ ...data, shift_rule_sets: [...data.shift_rule_sets, rs] });
    setRuleEdits((prev) => ({ ...prev, [rs.id]: [['', '00:00', '24:00']] }));
    setNewRule({ id: '', name: '', effectiveFrom: '' });
  };

  const setSeg = (rsId: string, idx: number, col: number, val: string) => {
    setRuleEdits((prev) => {
      const cur = (prev[rsId] ?? []).map((r) => [...r]);
      cur[idx][col] = val;
      return { ...prev, [rsId]: cur };
    });
  };

  const addSegRow = (rsId: string) => {
    setRuleEdits((prev) => ({ ...prev, [rsId]: [...(prev[rsId] ?? []), ['', '', '']] }));
  };

  const delSegRow = (rsId: string, idx: number) => {
    setRuleEdits((prev) => ({ ...prev, [rsId]: (prev[rsId] ?? []).filter((_, i) => i !== idx) }));
  };

  const linesById = new Map(data.lines.map((l) => [l.id, l]));
  const shiftsLabel = new Map(data.shifts.map((s) => [s.id, s.name]));

  return (
    <Modal
      title={`主数据配置（配置版本 v${data.config_version}）`}
      size="wide"
      onClose={onClose}
      footer={<>
        <span className="small muted grow" style={{ alignSelf: 'center' }}>保存后手机端下次 presence/bootstrap 会拉取新主数据</span>
        <button className="rbtn" onClick={onClose}>关闭</button>
        <button className="rbtn primary" onClick={() => saveAll(data)} disabled={busy}>{busy ? '保存中…' : '保存主数据'}</button>
      </>}
    >
      {error && <div className="notice error">{error}</div>}
      <h3>线体</h3>
      <table className="data-table mb8">
        <thead><tr><th>编号</th><th>名称</th><th>排序</th><th>启用</th><th>ID</th></tr></thead>
        <tbody>
          {data.lines.map((l) => (
            <tr key={l.id}>
              <td><input type="text" value={l.code} onChange={(e) => setData({ ...data, lines: data.lines.map((x) => (x.id === l.id ? { ...x, code: e.target.value } : x)) })} /></td>
              <td><input type="text" value={l.name} onChange={(e) => setData({ ...data, lines: data.lines.map((x) => (x.id === l.id ? { ...x, name: e.target.value } : x)) })} /></td>
              <td><input type="number" style={{ width: 64 }} value={l.sortOrder} onChange={(e) => setData({ ...data, lines: data.lines.map((x) => (x.id === l.id ? { ...x, sortOrder: Number(e.target.value) } : x)) })} /></td>
              <td><input type="checkbox" checked={l.active} onChange={() => toggleActive('lines', l.id)} /></td>
              <td className="mono">{l.id}</td>
            </tr>
          ))}
          <tr>
            <td><input type="text" placeholder="新线体编号" value={newLine.code} onChange={(e) => setNewLine({ ...newLine, code: e.target.value })} /></td>
            <td><input type="text" placeholder="新线体名称" value={newLine.name} onChange={(e) => setNewLine({ ...newLine, name: e.target.value })} /></td>
            <td colSpan={3}><button className="rbtn" onClick={addLine}>＋ 添加线体</button></td>
          </tr>
        </tbody>
      </table>

      <h3>工位</h3>
      <div className="small muted mb8">工位必须属于一个线体；编号在同一线体内唯一。工位清单由现场提供后在 PC 端补全。</div>
      <table className="data-table mb8">
        <thead><tr><th>线体</th><th>编号</th><th>名称</th><th>排序</th><th>启用</th><th>ID</th></tr></thead>
        <tbody>
          {data.stations.map((s) => (
            <tr key={s.id}>
              <td><select value={s.lineId} onChange={(e) => setData({ ...data, stations: data.stations.map((x) => (x.id === s.id ? { ...x, lineId: e.target.value } : x)) })}>
                {data.lines.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
              </select></td>
              <td><input type="text" value={s.code} onChange={(e) => setData({ ...data, stations: data.stations.map((x) => (x.id === s.id ? { ...x, code: e.target.value } : x)) })} /></td>
              <td><input type="text" value={s.name} onChange={(e) => setData({ ...data, stations: data.stations.map((x) => (x.id === s.id ? { ...x, name: e.target.value } : x)) })} /></td>
              <td><input type="number" style={{ width: 64 }} value={s.sortOrder} onChange={(e) => setData({ ...data, stations: data.stations.map((x) => (x.id === s.id ? { ...x, sortOrder: Number(e.target.value) } : x)) })} /></td>
              <td><input type="checkbox" checked={s.active} onChange={() => toggleActive('stations', s.id)} /></td>
              <td className="mono">{s.id}</td>
            </tr>
          ))}
          <tr>
            <td><select value={newStation.lineId} onChange={(e) => setNewStation({ ...newStation, lineId: e.target.value })}>
              <option value="">选择线体</option>
              {data.lines.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
            </select></td>
            <td><input type="text" placeholder="工位编号" value={newStation.code} onChange={(e) => setNewStation({ ...newStation, code: e.target.value })} /></td>
            <td><input type="text" placeholder="工位名称" value={newStation.name} onChange={(e) => setNewStation({ ...newStation, name: e.target.value })} /></td>
            <td colSpan={3}><button className="rbtn" onClick={addStation}>＋ 添加工位</button></td>
          </tr>
        </tbody>
      </table>

      <h3>问题归属</h3>
      <div className="small muted mb8">手机端/PC 端编辑记录时“问题归属”下拉选项；停用的选项不再出现在新记录下拉中。</div>
      <table className="data-table mb8">
        <thead><tr><th>编号</th><th>名称</th><th>排序</th><th>启用</th><th>ID</th></tr></thead>
        <tbody>
          {(data.ownership_options ?? []).map((o) => (
            <tr key={o.id}>
              <td><input type="text" value={o.code} onChange={(e) => setData({ ...data, ownership_options: (data.ownership_options ?? []).map((x) => (x.id === o.id ? { ...x, code: e.target.value } : x)) })} /></td>
              <td><input type="text" value={o.name} onChange={(e) => setData({ ...data, ownership_options: (data.ownership_options ?? []).map((x) => (x.id === o.id ? { ...x, name: e.target.value } : x)) })} /></td>
              <td><input type="number" style={{ width: 64 }} value={o.sortOrder} onChange={(e) => setData({ ...data, ownership_options: (data.ownership_options ?? []).map((x) => (x.id === o.id ? { ...x, sortOrder: Number(e.target.value) } : x)) })} /></td>
              <td><input type="checkbox" checked={o.active} onChange={() => toggleActive('ownership_options', o.id)} /></td>
              <td className="mono">{o.id}</td>
            </tr>
          ))}
          <tr>
            <td><input type="text" placeholder="归属编号（如 TOOLING）" value={newOwnership.code} onChange={(e) => setNewOwnership({ ...newOwnership, code: e.target.value })} /></td>
            <td><input type="text" placeholder="归属名称（如 工装夹具）" value={newOwnership.name} onChange={(e) => setNewOwnership({ ...newOwnership, name: e.target.value })} /></td>
            <td colSpan={3}><button className="rbtn" onClick={addOwnership}>＋ 添加问题归属</button></td>
          </tr>
        </tbody>
      </table>

      <h3>班次</h3>
      <table className="data-table mb8">
        <thead><tr><th>编号</th><th>名称</th><th>排序</th><th>启用</th><th>ID</th></tr></thead>
        <tbody>
          {data.shifts.map((s) => (
            <tr key={s.id}>
              <td><input type="text" value={s.code} onChange={(e) => setData({ ...data, shifts: data.shifts.map((x) => (x.id === s.id ? { ...x, code: e.target.value } : x)) })} /></td>
              <td><input type="text" value={s.name} onChange={(e) => setData({ ...data, shifts: data.shifts.map((x) => (x.id === s.id ? { ...x, name: e.target.value } : x)) })} /></td>
              <td><input type="number" style={{ width: 64 }} value={s.sortOrder} onChange={(e) => setData({ ...data, shifts: data.shifts.map((x) => (x.id === s.id ? { ...x, sortOrder: Number(e.target.value) } : x)) })} /></td>
              <td><input type="checkbox" checked={s.active} onChange={() => toggleActive('shifts', s.id)} /></td>
              <td className="mono">{s.id}</td>
            </tr>
          ))}
          <tr>
            <td><input type="text" placeholder="班次编号" value={newShift.code} onChange={(e) => setNewShift({ ...newShift, code: e.target.value })} /></td>
            <td><input type="text" placeholder="班次名称" value={newShift.name} onChange={(e) => setNewShift({ ...newShift, name: e.target.value })} /></td>
            <td colSpan={3}><button className="rbtn" onClick={addShift}>＋ 添加班次</button></td>
          </tr>
        </tbody>
      </table>

      <h3>班次规则（按生效日期匹配；必须无缝覆盖 00:00–24:00，不能重叠）</h3>
      <div className="notice warn">注意：默认示例为白班 08:00–20:00、夜班 20:00–次日 08:00（待确认）。跨零点段请把开始时间设得晚于结束时间（如 20:00–08:00），系统会把后半段归到前一天的业务日期。</div>
      {data.shift_rule_sets.map((rs) => {
        const rows = ruleEdits[rs.id] ?? rs.segments.map((g) => [g.shiftId, minutesToHHMM(g.startMinute), g.endMinute === 0 ? '24:00' : minutesToHHMM(g.endMinute)]);
        const editing = !!ruleEdits[rs.id];
        return (
          <div key={rs.id} className="device-card">
            <div className="name">
              <span>{rs.name}（{rs.id}）· 生效 {rs.effectiveFrom}{rs.effectiveTo ? ` ~ ${rs.effectiveTo}` : ' 起'}</span>
              <button className="rbtn" onClick={() => initRule(rs)}>{editing ? '已进入编辑' : '编辑规则段'}</button>
            </div>
            <table className="data-table">
              <thead><tr><th>班次</th><th>开始</th><th>结束</th><th>跨零点</th><th></th></tr></thead>
              <tbody>
                {rows.map((r, i) => {
                  const s = hhmmToMinutes(r[1] ?? ''); const e = hhmmToMinutes(r[2] === '24:00' ? '00:00' : (r[2] ?? ''));
                  const wraps = s !== null && e !== null && s > e;
                  return (
                    <tr key={i}>
                      <td>{editing
                        ? <select value={r[0]} onChange={(ev) => setSeg(rs.id, i, 0, ev.target.value)}>
                          <option value="">选择班次</option>
                          {data.shifts.map((sh) => <option key={sh.id} value={sh.id}>{sh.name}</option>)}
                        </select>
                        : (shiftsLabel.get(r[0]) ?? r[0])}</td>
                      <td>{editing ? <input type="text" style={{ width: 80 }} value={r[1]} onChange={(ev) => setSeg(rs.id, i, 1, ev.target.value)} placeholder="HH:mm" /> : r[1]}</td>
                      <td>{editing ? <input type="text" style={{ width: 80 }} value={r[2]} onChange={(ev) => setSeg(rs.id, i, 2, ev.target.value)} placeholder="HH:mm 或 24:00" /> : r[2]}</td>
                      <td>{wraps ? '是' : '否'}</td>
                      <td>{editing && <button className="rbtn danger" onClick={() => delSegRow(rs.id, i)}>删除</button>}</td>
                    </tr>
                  );
                })}
                {rows.length === 0 && <tr><td colSpan={5} className="muted">（未定义时间段，需至少覆盖 24 小时）</td></tr>}
              </tbody>
            </table>
            {editing && <button className="rbtn mt8" onClick={() => addSegRow(rs.id)}>＋ 添加时间段</button>}
          </div>
        );
      })}
      <div className="gap8 mb8">
        <input type="text" placeholder="规则集 ID（如 ruleset-v2）" value={newRule.id} onChange={(e) => setNewRule({ ...newRule, id: e.target.value })} />
        <input type="text" placeholder="名称" value={newRule.name} onChange={(e) => setNewRule({ ...newRule, name: e.target.value })} />
        <input type="date" value={newRule.effectiveFrom} onChange={(e) => setNewRule({ ...newRule, effectiveFrom: e.target.value })} />
        <button className="rbtn" onClick={addRule}>＋ 新增规则集</button>
      </div>
      <div className="small muted">调整规则不会自动重算已入库记录；如需更正历史归类，请在台账选中记录后使用“重新归类”并填写原因。</div>
    </Modal>
  );
}
