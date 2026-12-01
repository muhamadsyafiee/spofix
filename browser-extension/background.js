const menuId = "open-writing-toolkit";

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.create({
    id: menuId,
    title: "Open in Writing Toolkit",
    contexts: ["selection"]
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
      showError(reply?.error || "Open Writing Toolkit and retry.");
    }
  } catch {
    showError("Install or reopen the Writing Toolkit Windows app, then retry.");
  }
});

function showError(message) {
  chrome.notifications.create({ type: "basic", iconUrl: "icon.png", title: "Writing Toolkit", message });
}
