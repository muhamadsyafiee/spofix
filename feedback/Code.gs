const categories = ['Bug', 'Feature request', 'Improvement'];
const tabName = 'Feedback';

function setupFeedbackSheet() {
  const lock = LockService.getScriptLock();
  lock.waitLock(5000);
  try {
    const properties = PropertiesService.getScriptProperties();
    const existing = properties.getProperty('SPOFIX_SHEET_ID');
    if (existing) {
      const url = SpreadsheetApp.openById(existing).getUrl();
      console.log(url);
      return url;
    }

    const book = SpreadsheetApp.create('Spofix Feedback');
    const sheet = book.getSheets()[0];
    sheet.setName(tabName);
    sheet.getRange(1, 1, 1, 5).setValues([['Received (UTC)', 'Category', 'Title', 'Details', 'Feedback ID']])
      .setFontWeight('bold').setBackground('#eeeeee');
    sheet.setFrozenRows(1);
    [202, 150, 260, 475, 290].forEach((width, index) => sheet.setColumnWidth(index + 1, width));
    properties.setProperty('SPOFIX_SHEET_ID', book.getId());
    console.log(book.getUrl());
    return book.getUrl();
  } finally {
    lock.releaseLock();
  }
}

function doGet() {
  return reply({ ready: Boolean(PropertiesService.getScriptProperties().getProperty('SPOFIX_SHEET_ID')) });
}

function doPost(event) {
  const post = event && event.postData;
  if (!post || post.length > 40000 || typeof post.contents !== 'string' ||
      !/^application\/json\b/i.test(post.type || '')) {
    return reply({ ok: false });
  }

  let record;
  try {
    record = JSON.parse(post.contents);
  } catch {
    return reply({ ok: false });
  }
  if (!record || typeof record.id !== 'string' ||
      !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(record.id) ||
      !categories.includes(record.category) ||
      typeof record.title !== 'string' || !record.title.trim() || record.title.length > 120 ||
      typeof record.details !== 'string' || record.details.length > 6000) {
    return reply({ ok: false });
  }

  const lock = LockService.getScriptLock();
  if (!lock.tryLock(5000)) return reply({ ok: false });
  try {
    const cache = CacheService.getScriptCache();
    const windowKey = 'accepted-' + Math.floor(Date.now() / 60000);
    const count = Number(cache.get(windowKey) || 0);
    if (count >= 90) return reply({ ok: false });

    const sheetId = PropertiesService.getScriptProperties().getProperty('SPOFIX_SHEET_ID');
    if (!sheetId) return reply({ ok: false });
    const sheet = SpreadsheetApp.openById(sheetId).getSheetByName(tabName);
    const last = sheet.getLastRow();
    const seen = last > 1 && sheet.getRange(2, 5, last - 1, 1)
      .createTextFinder(record.id).matchEntireCell(true).findNext();
    if (!seen) {
      sheet.appendRow([new Date().toISOString(), record.category, plainCell(record.title), plainCell(record.details), record.id]);
      SpreadsheetApp.flush();
      cache.put(windowKey, String(count + 1), 65);
    }
    return reply({ ok: true, id: record.id });
  } finally {
    lock.releaseLock();
  }
}

function plainCell(value) {
  return /^[\s']*[=+\-@]/.test(value) ? "'" + value : value;
}

function reply(data) {
  return ContentService.createTextOutput(JSON.stringify(data)).setMimeType(ContentService.MimeType.JSON);
}
