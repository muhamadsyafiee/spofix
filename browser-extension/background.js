const menuId = "open-writing-toolkit";

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: menuId,
      title: "Open in Spofix",
      contexts: ["selection"]
    });
  });
});

chrome.contextMenus.onClicked.addListener(async (info) => {
  if (info.menuItemId !== menuId || !info.selectionText) {
    return;
  }
  if (info.selectionText.length > 16000) {
    showError("Select up to 16,000 characters and try again.");
    return;
  }
  try {
    const reply = await chrome.runtime.sendNativeMessage("com.writingtoolkit.desktop", {
      command: "browser",
      text: info.selectionText
    });
    if (!reply?.ok) {
      showError(reply?.error || "Open Spofix and retry.");
    }
  } catch {
    showError("Install or reopen the Spofix Windows app, then retry.");
  }
});

function showError(message) {
  chrome.notifications.create({ type: "basic", iconUrl: "icon.png", title: "Spofix", message });
}
