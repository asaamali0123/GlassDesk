(() => {
const T = `Home=ہوم;Submit Complaint=شکایت درج کریں;File Complaint=شکایت درج کریں;File a Civic Complaint=شہری شکایت درج کریں;My Complaints=میری شکایات;Track Complaint=شکایت کی پیروی;Verification Queue=تصدیق کی فہرست;Department Tasks=محکمانہ کام;Disputes & Overdue=اعتراضات اور تاخیر;Disputes & Reopenings=اعتراضات اور دوبارہ کھولنا;Transfer Oversight=منتقلی کی نگرانی;Analytics=تجزیات;Predictions=پیش گوئیاں;Reports=رپورٹس;Staff=عملہ;SLA Settings=ایس ایل اے ترتیبات;Audit Logs=آڈٹ لاگز;Alerts=اطلاعات;Sign In=لاگ اِن;Sign Out=لاگ آؤٹ;Citizen Register=شہری رجسٹریشن;Dark=گہرا;Light=روشن;Every Concern. Clear Progress.=ہر مسئلہ، واضح پیش رفت;Every Concern,=ہر مسئلہ،;Clear Progress=واضح پیش رفت;Your online one-window for civic complaints=شہری شکایات کے لیے آپ کی آن لائن ون ونڈو;Explore Services=خدمات دیکھیں;Explore=دیکھیں;Available Services=دستیاب خدمات;Cleanliness & Parks=صفائی اور پارک;Water & Sewerage=پانی اور سیوریج;Public Health=صحتِ عامہ;Schools=اسکول;Roads & Traffic=سڑکیں اور ٹریفک;Complaint Tracking=شکایت کی پیروی;now on Glass Desk=اب گلاس ڈیسک پر;File a complaint online=آن لائن شکایت درج کریں;Track progress step by step=ہر مرحلے کی پیش رفت دیکھیں;Confirm or dispute the resolution=حل کی تصدیق کریں یا اعتراض کریں;✓ Verified=✓ تصدیق شدہ;⟳ In progress=⟳ کام جاری;★ Resolved=★ حل شدہ;SUBMITTED=جمع شدہ;ASSIGNED=تفویض شدہ;RESOLVED=حل شدہ;Submitted=جمع شدہ;Resolved=حل شدہ;Status=حالت;Current Status=موجودہ حالت;Reference ID=حوالہ نمبر;Action=کارروائی;Cancel=منسوخ;Filter=فلٹر;Clear=صاف کریں;Complaint=شکایت;Department=محکمہ;Complaint Title=شکایت کا عنوان;Civic Category=زمرہ;Approximate Area / Locality=علاقہ / محلہ;Perceived Urgency=فوری نوعیت;Issue Description=مسئلے کی تفصیل;Supporting Evidence Files (Optional)=ثبوت کی فائلیں (اختیاری);Evidence Caption / Context (Optional)=ثبوت کی وضاحت (اختیاری);Email Address=ای میل;Password=پاس ورڈ;Confirm Password=پاس ورڈ دوبارہ لکھیں;Full Name=پورا نام;No Complaints Filed Yet=ابھی کوئی شکایت درج نہیں;No Notifications Yet=ابھی کوئی اطلاع نہیں;Queue is Empty=فہرست خالی ہے;Mark Read=پڑھا ہوا;In-App Notifications=اطلاعات;Details →=تفصیل ←;Track Complaint →=پیروی کریں ←;Next=آگے;Back=پیچھے;The problem=مسئلہ;Place and details=جگہ اور تفصیل;Photos and send=تصاویر اور ارسال;Help=مدد;How can we help?=ہم کیسے مدد کریں؟;How do I file a complaint?=شکایت کیسے درج کروں؟;Sign in as a citizen, choose Submit Complaint and follow the three steps.=بطور شہری لاگ اِن کریں، شکایت درج کریں چنیں اور تین مراحل مکمل کریں۔;How do I check progress?=پیش رفت کیسے دیکھوں؟;Open My Complaints and select your complaint to see its history.=میری شکایات کھولیں اور تفصیل دیکھنے کے لیے اپنی شکایت منتخب کریں۔;What if the problem is not fixed?=اگر مسئلہ حل نہ ہو؟;Open the resolved complaint and dispute the resolution. A supervisor will review it.=حل شدہ شکایت کھول کر اعتراض کریں۔ سپروائزر اس کا جائزہ لے گا۔;Close=بند کریں`;
const map = new Map(T.split(';').map(p => p.split('=')));
const $ = s => document.querySelector(s), all = s => [...document.querySelectorAll(s)];
const get = k => { try { return localStorage.getItem(k); } catch { return null; } };
const put = (k, v) => { try { localStorage.setItem(k, v); } catch {} };

const form = $('form[action*="Submit" i][enctype]');
if (form) {
  const groups = [...form.querySelectorAll('.form-group')];
  if (groups.length >= 7) {
    const sets = [groups.slice(0, 2), groups.slice(2, 5), groups.slice(5)];
    const bar = document.createElement('ol'); bar.className = 'steps';
    bar.innerHTML = '<li>The problem</li><li>Place and details</li><li>Photos and send</li>';
    form.prepend(bar);
    const send = form.querySelector('[type=submit]');
    const make = (t, c) => { const b = document.createElement('button'); b.type = 'button'; b.className = 'btn ' + c; b.textContent = t; return b; };
    const back = make('Back', 'btn-secondary'), next = make('Next', 'btn-primary'), row = document.createElement('div');
    row.className = 'wizard-row'; row.append(back, next); send.before(row);
    let i = 0;
    const show = n => { i = n; sets.forEach((s, k) => s.forEach(g => g.hidden = k !== n)); [...bar.children].forEach((li, k) => li.className = k === n ? 'on' : ''); back.hidden = !n; next.hidden = n === 2; send.hidden = n !== 2; };
    next.onclick = () => { const bad = sets[i].flatMap(g => [...g.querySelectorAll('input,select,textarea')]).find(f => f.type !== 'file' && !f.value.trim() && f.name !== 'EvidenceCaption'); if (bad) { bad.focus(); bad.classList.add('missing'); bad.oninput = () => bad.classList.remove('missing'); } else show(i + 1); };
    back.onclick = () => show(i - 1);
    form.addEventListener('keydown', e => { if (e.key === 'Enter' && e.target.tagName === 'INPUT' && i < 2) { e.preventDefault(); next.click(); } });
    const wrong = sets.findIndex(s => s.some(g => g.querySelector('.field-validation-error, .input-validation-error')));
    show(Math.max(wrong, 0));
  }
}

all('.data-table:not([data-no-search])').forEach(t => {
  const box = document.createElement('input'); box.type = 'search'; box.className = 'form-control table-search';
  box.placeholder = 'Search this list...'; box.setAttribute('aria-label', 'Search this list');
  box.oninput = () => [...t.tBodies].forEach(b => [...b.rows].forEach(r => r.hidden = !r.textContent.toLowerCase().includes(box.value.toLowerCase())));
  t.before(box);
});

const help = $('#help'), helpBtn = $('#helpBtn');
if (help && helpBtn) helpBtn.onclick = () => help.showModal();

let size = +get('gd-size') || 100;
const root = document.documentElement;
const apply = () => { root.style.fontSize = size + '%'; put('gd-size', size); };
const bigger = $('#bigger'), smaller = $('#smaller'), contrast = $('#contrast');
if (bigger) bigger.onclick = () => { size = Math.min(size + 10, 140); apply(); };
if (smaller) smaller.onclick = () => { size = Math.max(size - 10, 90); apply(); };
if (contrast) contrast.onclick = () => put('gd-contrast', root.classList.toggle('contrast') ? '1' : '');
apply(); if (get('gd-contrast')) root.classList.add('contrast');

const lang = $('#lang');
if (lang) {
  if (get('gd-lang') === 'ur') {
    root.lang = 'ur'; root.dir = 'rtl'; lang.textContent = 'English';
    const walk = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let n; (n = walk.nextNode());) {
      if (n.parentElement && n.parentElement.closest('script,#lang,textarea')) continue;
      const key = n.nodeValue.trim().replace(/\s+/g, ' '), hit = map.get(key);
      if (hit) n.nodeValue = n.nodeValue.replace(n.nodeValue.trim(), hit);
    }
    all('input[type=search]').forEach(e => e.placeholder = 'تلاش کریں...');
  }
  lang.onclick = () => { put('gd-lang', get('gd-lang') === 'ur' ? '' : 'ur'); location.reload(); };
}
})();
