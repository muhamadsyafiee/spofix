# Spofix feedback delivery

The Windows app saves new feedback locally before sending it. Each message has a random delivery ID so a retry can confirm the same record without adding another row. Feedback saved before the app displayed the Google Sheets notice stays local.

## Deploy the receiver

1. Create an [Apps Script project](https://script.google.com/), paste [Code.gs](Code.gs), and save it.
2. Run `setupFeedbackSheet` from the script editor to create the private **Spofix Feedback** spreadsheet and register its ID. Use the spreadsheet URL in the execution log. To use an existing spreadsheet, set `SPOFIX_SHEET_ID` under **Project Settings → Script properties** instead. The **Feedback** tab must have these headers in row 1, in order.

   `Received (UTC)` · `Category` · `Title` · `Details` · `Feedback ID`
3. Choose **Deploy → New deployment → Web app**. Run as the deploying account, with anonymous access so desktop copies can post without a shared credential. The owner must authorize spreadsheet access. The script accepts validated write requests and exposes no feedback rows.
4. Put the resulting `https://script.google.com/macros/s/.../exec` URL in [feedback-endpoint.json](../feedback-endpoint.json) on the repository’s `main` branch. Installed copies fetch this setting automatically. Leave it `null` until the receiver is authorized and deployed.
5. Send a clearly labelled test record from Spofix. Check that one row appears and that the local record changes from **Waiting to send** to **Sent to Google Sheets**.

Configure the web app only under an account that is authorized to receive users’ feedback. The web app URL is a public write endpoint. The spreadsheet itself remains access-controlled.
