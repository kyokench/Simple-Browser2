using Microsoft.Web.WebView2.Core;

sealed partial class Browser
{
    private static async void ShowManualWeek(CoreWebView2 core)
    {
        try { await core.ExecuteScriptAsync(WeekScript); }
        catch (System.InvalidOperationException) { /* Window closed during navigation. */ }
        catch (System.Runtime.InteropServices.COMException) { /* WebView closed. */ }
    }

    private const string WeekScript = @"// マニュアルから開いた場合だけ、元サイトの入力欄と保存処理を使う。
(async () => {
  if (location.href !== 'https://luzzblog.com/calender/index.php#manual-week') return;
  const table = document.querySelector('textarea[data-date]')?.closest('table');
  if (!table) return;
  const today = () => new Date(new Date().toLocaleDateString('sv-SE', {timeZone:'Asia/Tokyo'}) + 'T12:00:00');
  const shift = (d, days) => new Date(d.getFullYear(), d.getMonth(), d.getDate()+days, 12);
  const currentSunday = () => { const d = today(); return shift(d, -d.getDay()); };
  const pad = n => String(n).padStart(2,'0');
  const key = d => [d.getFullYear(), pad(d.getMonth()+1), pad(d.getDate())].join('-');
  const template = table.querySelector('textarea[data-date]');
  let sunday = currentSunday();
  let view = table;
  const controls = document.createElement('div');
  controls.style.cssText = 'display:flex;align-items:center;gap:8px;padding:10px 0;flex-wrap:wrap';
  const status = document.createElement('span');
  status.setAttribute('role','status');
  const buttons = ['◀ 前の週','今週','次の週 ▶'].map((text,i) => {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.textContent = text;
    btn.style.cssText = 'cursor:pointer;padding:8px 16px;border-radius:7px;border:1px solid #8996a8;background:' +
      (i === 1 ? '#2053a2;color:white' : '#f5f7fb;color:#18253b');
    btn.onclick = () => display(i === 1 ? currentSunday() : shift(sunday, (i-1)*7));
    controls.append(btn);
    return btn;
  });
  controls.append(status);
  table.before(controls);

  async function display(start) {
    const initial = view === table;
    const dates = Array.from({length:7}, (_,i) => shift(start,i));
    const now = today();
    const oldFields = view.querySelectorAll('textarea[data-date]');
    buttons.forEach(b => b.disabled = true);
    oldFields.forEach(f => f.readOnly = true);
    let savingWeek = true;
    try {
      if (pending.size) {
        status.textContent = '保存中…';
        await persist();
        if (pending.size) await persist();
        if (pending.size) throw Error();
      }
      savingWeek = false;
      status.textContent = '読み込み中…';
      const months = new Map();
      for (const d of dates) {
        const month = key(d).slice(0,7);
        if (months.has(month)) continue;
        if (initial && table.querySelector('textarea[data-date=""'+month+'-01""]')) {
          months.set(month, table);
          continue;
        }
        const url = new URL(location.pathname, location.origin);
        url.searchParams.set('y', d.getFullYear());
        url.searchParams.set('m', d.getMonth()+1);
        const response = await fetch(url, {redirect:'error', cache:'no-store'});
        if (!response.ok) throw Error();
        months.set(month, new DOMParser().parseFromString(await response.text(), 'text/html'));
      }
      const fields = dates.map(d => {
        const date = key(d);
        const source = months.get(date.slice(0,7)).querySelector('textarea[data-date=""'+date+'""]');
        if (!source || !source.getAttribute('oninput')?.includes('autoSave')) throw Error();
        const field = template.cloneNode(false);
        field.readOnly = false;
        field.dataset.date = date;
        field.value = source.value;
        return field;
      });
      const week = document.createElement('section');
      week.setAttribute('aria-label', '週間予定');
      week.style.cssText = 'display:grid;flex:1;min-height:0;grid-template-rows:minmax(0,1fr);grid-template-columns:repeat(7,minmax(125px,1fr));gap:5px;overflow:auto';
      fields.forEach((field, i) => {
        const label = document.createElement('label');
        const d = dates[i];
        label.textContent = d.toLocaleDateString('ja-JP', {month:'numeric',day:'numeric',weekday:'short'});
        label.style.cssText = 'display:flex;flex-direction:column;min-height:0;text-align:center;padding:6px;font-weight:bold;border-radius:8px';
        if (key(d) === key(now)) label.style.background = 'rgba(60,150,245,.23)';
        field.style.cssText = 'display:block;width:100%;box-sizing:border-box;margin-top:10px;flex:1 1 0;min-height:0!important;height:0!important;resize:none;padding:8px;font:normal 15px/1.6 sans-serif;color:inherit;background:transparent;border:1px solid #9199a680;border-radius:6px;overflow:auto';
        label.append(field);
        week.append(label);
      });
      view.replaceWith(week);
      view = week;
      sunday = start;
      const area = document.getElementById('calendarArea');
      if (area) {
        document.body.style.cssText += ';display:flex;flex-direction:column;box-sizing:border-box;height:100dvh;margin:0;padding:8px 8px 14px;overflow:auto';
        area.parentElement.style.cssText += ';flex:1;min-height:160px;height:auto;box-sizing:border-box;overflow:hidden';
        area.style.cssText = 'display:flex;flex-direction:column;width:100%;flex:1;min-width:0;min-height:0;height:100%;box-sizing:border-box;overflow:auto';
        controls.style.flexShrink = '0';
      }
      const sidebar = document.getElementById('sidebar');
      if (sidebar) sidebar.style.display = 'none';
      document.title = '週間予定 ' + key(dates[0]) + ' ～ ' + key(dates[6]);
      const title = document.querySelector('.top-bar .title');
      if (title) title.textContent = document.title;
      const links = document.querySelectorAll('.nav-left a[href^=""?y=""]');
      if (links.length) {
        links[0].href = 'index.php';
        links[0].textContent = '月表示';
        for (const link of Array.from(links).slice(1)) link.remove();
      }
        status.textContent = key(start) + ' ～ ' + key(dates[6]);
    } catch {
      status.textContent = savingWeek ? '保存できませんでした。入力内容を確認して再度お試しください。' : '予定を読み込めませんでした。もう一度お試しください。';
    } finally {
      oldFields.forEach(f => f.readOnly = false);
      buttons.forEach(b => b.disabled = false);
    }
  }
  await display(sunday);
})();
";
}


