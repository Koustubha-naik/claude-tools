'use strict';

/*
 * Minimal WYSIWYG
 *
 *  1. Text helpers       small functions that only work on strings
 *  2. Editor helpers     reading and inserting around the cursor
 *  3. Interface helpers  buttons, cards, messages, changing Obsidian's own methods
 *  4. Editor actions     heading, table, code block, link, divider
 *  5. HTML clean-up      repairs HTML pasted from other apps
 *  6. ImageStore         naming, saving, linking and finding images
 *  7. Clipboard          paste, drop, copy
 *  8. Dialogs            table size, link, discard edits
 *  9. Drawing            the edits an image can have
 * 10. ImageDialog        the image editor
 * 11. Toolbar            the bar above each note
 * 12. Fresh start        no old tabs or open folders after a restart
 * 13. Machine notes      a ready-made note for each target machine
 * 14. Locks              notes that can only be read
 * 15. Attachments        sorted by note folder and kind, can be hidden
 * 16. Link previews      a card with title and picture below a web link
 * 17. File cards         name, type and size of an attached file
 * 18. Safe opening       a click shows a file in its folder, programs never start
 * 19. Viewers            controls for videos, audio and PDFs
 * 20. Plugin             connects everything to Obsidian
 */

const {
  Component, MarkdownView, Menu, Modal, Notice, Plugin, Setting, TFolder,
  debounce, editorLivePreviewField, htmlToMarkdown, normalizePath, requestUrl, setIcon,
} = require('obsidian');
const { StateField } = require('@codemirror/state');
const { Decoration, EditorView, WidgetType } = require('@codemirror/view');
const { statSync, promises: { rmdir } } = require('fs');
const { extname } = require('path');
const { fileURLToPath } = require('url');

const CODE_LANGUAGES = ['', 'bash', 'powershell', 'python', 'c', 'cpp', 'csharp', 'php', 'javascript', 'sql', 'html', 'json', 'yaml'];
const IMAGE_TYPES = ['png', 'jpg', 'jpeg', 'webp', 'bmp', 'gif', 'svg', 'avif'];
const isImageType = (extension) => IMAGE_TYPES.includes(extension.toLowerCase());
const DRAWABLE_TYPES = ['png', 'jpg', 'jpeg', 'webp', 'bmp'];
const OBSIDIAN_HTML = '<!-- obsidian -->'; // marks HTML that was copied from a note

// ---------------------------------------------------------------------------
// 1. Text helpers
// ---------------------------------------------------------------------------

const clamp = (value, min, max) => Math.max(min, Math.min(max, value));

/** "1 image", "3 images" */
const plural = (count, noun) => `${count} ${noun}${count === 1 ? '' : 's'}`;

/** True for the folder itself and everything below it. */
const isInside = (path, folder) => path === folder || path.startsWith(`${folder}/`);

/** Drop what Windows does not allow in a file name, or what would break a link to it. */
function cleanFileName(name) {
  return name
    .replace(/[\\/:*?"<>|#^[\]]+/g, ' ')
    .replace(/\s+/g, ' ')
    .replace(/^[. ]+|[. ]+$/g, '');
}

/** "My Box: web/01" -> "My-Box-web-01" */
function slug(name) {
  return name
    .replace(/[\\/:*?"<>|#^[\]%]+/g, ' ')
    .trim()
    .replace(/[\s-]+/g, '-')
    .replace(/^[-.]+|[-.]+$/g, '') || 'image';
}

/** Captions live inside the image link, so drop the characters that would break it. */
function cleanCaption(text) {
  const caption = text.replace(/[|\s]+/g, ' ').replace(/\[/g, '(').replace(/\]/g, ')').trim();
  return isWidth(caption) ? caption + '.' : caption; // a bare number would be read as a width
}

/** Obsidian image widths look like "300" or "300x200". */
const isWidth = (text) => /^\d+(x\d+)?$/.test(text);

const joinLabel = (caption, width) => [caption, width].filter(Boolean).join('|');

/** The image extension for a file name, falling back to its MIME type and then to png. */
function imageExtension(name, mimeType = '') {
  let ext = (/\.([a-z0-9]+)$/i.exec(name)?.[1] ?? '').toLowerCase();
  if (!IMAGE_TYPES.includes(ext)) ext = mimeType.replace('image/', '').replace('svg+xml', 'svg');
  if (ext === 'jpeg') ext = 'jpg';
  return IMAGE_TYPES.includes(ext) ? ext : 'png';
}

/** Wrap text in a code fence longer than any run of backticks inside it. */
function fenced(text, language = '') {
  const longest = Math.max(2, ...(text.match(/`+/g) ?? []).map((run) => run.length));
  const fence = '`'.repeat(longest + 1);
  return `${fence}${language}\n${text}\n${fence}`;
}

const fencedPaste = (text) => fenced(text.replace(/^\n+|\s+$/g, ''));

const normalizeText = (text) => text.replace(/\r\n?/g, '\n').replace(/\u00a0/g, ' ');

const TERMINAL_LINES = [
  // Prompts
  /^\$ \S/,
  /^[\w.-]+@[\w.-]+[: ~].*[$#%]( |$)/,
  /^\[[\w.-]+@[\w.-]+ .*\][$#]/,
  /^PS [A-Z]:\\.*>/,
  /^[A-Z]:\\[^>]*>/,
  /^[┌└]──/,
  /^(msf\d?|meterpreter|mysql|sqlite|smb: ).*> ?/,
  // nmap, ls -l and scripts
  /^PORT\s+STATE\s+SERVICE/,
  /^\d+\/(tcp|udp)\s+\w+/,
  /^[dlbcps-]([r-][w-][xsStT-]){3}/,
  /^#!\//,
];
const MARKDOWN_LINE = /^\s*([-*+]|\d+[.)]|#{1,6}|>) |^\s*\|.*\|\s*$/;
const COLUMNS_LINE = /\S {2,}\S.* {2,}\S/;
const CODE_LINE = /[{};]\s*$|^\s*(def|class|for|if|while|with|else|elif|try|except)\b.*:\s*$/;
const INDENTED_LINE = /^(\t| {2,})\S/;

/** Plain text that only makes sense with its columns and line breaks kept. */
function looksLikeTerminal(text) {
  const lines = text.split('\n').filter((line) => line.trim());
  const count = (pattern) => lines.filter((line) => pattern.test(line)).length;

  if (lines.length < 2 || /^\s*(```|~~~)/m.test(text)) return false;
  if (TERMINAL_LINES.some(count)) return true;
  if (count(MARKDOWN_LINE)) return false;

  const hasColumns = count(COLUMNS_LINE) >= Math.max(2, lines.length / 2);
  const hasCode = count(CODE_LINE) >= Math.max(1, lines.length * 0.3) && count(INDENTED_LINE) > 0;
  return hasColumns || hasCode;
}

// ---------------------------------------------------------------------------
// 2. Editor helpers
// ---------------------------------------------------------------------------

/** The selection, and the text around it on the same lines. */
function selectionContext(editor) {
  const from = editor.getCursor('from');
  const to = editor.getCursor('to');
  return {
    from,
    to,
    before: editor.getLine(from.line).slice(0, from.ch),
    after: editor.getLine(to.line).slice(to.ch),
  };
}

/** Insert text as its own block, with blank lines around it. Returns the block's first line. */
function insertBlock(editor, text) {
  const { from, to, before, after } = selectionContext(editor);
  let lead = '';
  if (before.trim()) lead = '\n\n';
  else if (from.line > 0 && editor.getLine(from.line - 1).trim()) lead = '\n';

  const start = { line: from.line, ch: before.trim() ? from.ch : 0 };
  editor.replaceRange(lead + text + (after.trim() ? '\n\n' : '\n'), start, to);
  return from.line + lead.length;
}

/** Insert pasted Markdown at the cursor. Blocks such as tables and code get their own lines. */
function insertMarkdown(editor, markdown) {
  const { from, to, before, after } = selectionContext(editor);
  const isList = /^\s*([-*+]|\d+[.)]) /.test(markdown);
  const isBlock = isList || /^(#{1,6} |\||`{3,}|> )/.test(markdown);
  const endsWithBlock = /(^|\n)(`{3,}|\|.*\|)$/.test(markdown);
  const emptyItem = /^(\s*)([-*+]|\d+[.)]) (\[.\] )?$/.exec(before);

  let start = from;
  let text = markdown;
  if (isList && emptyItem) {
    // Pasting a list into an empty list item: replace the item instead of nesting bullets.
    const indent = emptyItem[1];
    start = { line: from.line, ch: 0 };
    text = text.split('\n').map((line) => (line ? indent + line : line)).join('\n');
  } else if (isBlock && before.trim()) {
    text = '\n\n' + text;
  }
  if (endsWithBlock) text += after.trim() ? '\n\n' : '\n';

  editor.replaceRange(text, start, to);
  const end = editor.offsetToPos(editor.posToOffset(start) + text.length);
  editor.setCursor(end);
  editor.scrollIntoView({ from: end, to: end });
}

const FENCE = /^(\s*)(`{3,}|~{3,})(.*)$/;

/** The code block that a line belongs to, counting its fences, or null. */
function findCodeBlock(editor, line) {
  let open = null;
  for (let i = 0; i < editor.lineCount(); i++) {
    const match = FENCE.exec(editor.getLine(i));
    if (!match) continue;
    const [, indent, fence, rest] = match;
    if (!open) {
      if (i > line) return null;
      open = { line: i, indent, fence };
    } else if (fence[0] === open.fence[0] && fence.length >= open.fence.length && !rest.trim()) {
      if (line <= i) return open;
      open = null;
    }
  }
  return open;
}

/** Like findCodeBlock, but only for the lines between the fences. */
function findCodeAround(editor, line) {
  return FENCE.test(editor.getLine(line)) ? null : findCodeBlock(editor, line);
}

// ---------------------------------------------------------------------------
// 3. Interface helpers
// ---------------------------------------------------------------------------

/** Tell the user what went wrong. The details go to the developer console. */
function reportError(message, error) {
  console.error(error);
  new Notice(message);
}

function setButton(el, icon, label) {
  setIcon(el, icon);
  el.setAttribute('aria-label', label);
}

function iconButton(parent, icon, label, onClick, cssClass = 'wy-button') {
  const el = parent.createEl('button', { cls: `clickable-icon ${cssClass}`, attr: { 'aria-label': label } });
  if (icon) setIcon(el, icon);
  el.onclick = onClick;
  return el;
}

/** The box used for web links and attached files. */
function createCard(parent, { label, title, description, detail, onClick }) {
  const card = parent.createDiv({ cls: 'wy-card', attr: { 'aria-label': label } });
  const text = card.createDiv('wy-card-text');
  text.createDiv({ cls: 'wy-card-title', text: title });
  if (description) text.createDiv({ cls: 'wy-card-description', text: description });
  text.createDiv({ cls: 'wy-card-site', text: detail });
  card.onclick = onClick;
  return card;
}

/** Run something when Enter is pressed, but not while an input method is composing text. */
function onEnter(el, run) {
  el.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter' || e.isComposing) return;
    e.preventDefault();
    run();
  });
}

/** Focus a field once the window it is in has opened. */
const focusSoon = (input) => window.setTimeout(() => input.focus(), 0);

/** Swap one of Obsidian's own methods until the plugin is switched off. `make` gets the original. */
function replaceMethod(plugin, object, name, make) {
  const original = object[name];
  object[name] = make(original);
  plugin.register(() => { object[name] = original; });
}

// ---------------------------------------------------------------------------
// 4. Editor actions
// ---------------------------------------------------------------------------

/** Turn the selected lines into headings. Level 0 makes them normal text. */
function setHeading(editor, level) {
  const { from, to } = selectionContext(editor);
  const text = level ? '#'.repeat(level) + ' ' : '';
  const changes = [];
  for (let line = from.line; line <= to.line; line++) {
    const old = /^#{1,6}\s+/.exec(editor.getLine(line))?.[0] ?? '';
    changes.push({ from: { line, ch: 0 }, to: { line, ch: old.length }, text });
  }
  editor.transaction({ changes });
  editor.focus();
}

function insertTable(app, editor) {
  new TableDialog(app, (rows, columns) => {
    const row = '|' + '   |'.repeat(columns);
    const divider = '|' + ' --- |'.repeat(columns);
    const body = Array(rows - 1).fill(row);
    const line = insertBlock(editor, [row, divider, ...body].join('\n'));
    editor.focus();
    editor.setCursor({ line, ch: 2 });
  }).open();
}

/** Put the selection in a code block, or change the language of the block at the cursor. */
function setCodeBlock(editor, language) {
  const block = findCodeBlock(editor, editor.getCursor('from').line);
  if (block) {
    const { line, indent, fence } = block;
    editor.replaceRange(indent + fence + language, { line, ch: 0 }, { line, ch: editor.getLine(line).length });
  } else {
    const line = insertBlock(editor, fenced(editor.getSelection(), language));
    editor.setCursor({ line: line + 1, ch: 0 });
  }
  editor.focus();
}

/** Add a link, or edit the one at the cursor. */
function editLink(app, editor) {
  let { from, to } = selectionContext(editor);
  let text = editor.getSelection();
  let url = '';
  if (from.line === to.line) {
    const { line } = from;
    for (const match of editor.getLine(line).matchAll(/(?<!!)\[([^\]]*)\]\(([^)]*)\)/g)) {
      const start = match.index;
      const end = start + match[0].length;
      if (from.ch < start || to.ch > end) continue;
      [, text, url] = match;
      from = { line, ch: start };
      to = { line, ch: end };
    }
  }
  if (!url && /^https?:\/\/\S+$/.test(text)) url = text;

  new LinkDialog(app, text, url, (newText, newUrl) => {
    const safeUrl = newUrl.replace(/ /g, '%20').replace(/\(/g, '%28').replace(/\)/g, '%29');
    const link = `[${newText}](${safeUrl})`;
    editor.replaceRange(link, from, to);
    editor.setCursor({ line: from.line, ch: from.ch + link.length });
    editor.focus();
  }).open();
}

function insertDivider(editor) {
  const line = insertBlock(editor, '---');
  editor.setCursor({ line: line + 1, ch: 0 });
  editor.focus();
}

// ---------------------------------------------------------------------------
// 5. HTML clean-up
// ---------------------------------------------------------------------------

const styleOf = (el) => el.getAttribute('style') ?? '';
const unwrap = (el) => el.replaceWith(...Array.from(el.childNodes));

/** Move everything inside an element into a new element of another type. */
function moveInto(tag, el) {
  const target = el.ownerDocument.createElement(tag);
  target.append(...Array.from(el.childNodes));
  return target;
}

/** Turn what was copied into Markdown. Returns null when Obsidian should paste it itself. */
function clipboardToMarkdown(text, html) {
  if (html.includes(OBSIDIAN_HTML)) return null; // copied from a note: Obsidian keeps it exact
  if (!html) return looksLikeTerminal(text) ? fencedPaste(text) : null;

  const doc = new DOMParser().parseFromString(html, 'text/html');
  if (text && isCodeHtml(doc)) return text.trim().includes('\n') ? fencedPaste(text) : text;
  try {
    cleanHtml(doc);
    return htmlToMarkdown(doc.body).trim() || null;
  } catch (error) {
    console.error(error);
    return null;
  }
}

/** Code editors and terminals copy HTML where every piece is monospace with fixed spaces. */
function isCodeHtml(doc) {
  const isMonospace = (el) => /monospace|consolas|courier|menlo|monaco/i.test(styleOf(el));
  const keepsSpaces = (el) => el.tagName === 'PRE' || /white-space(-collapse)?:\s*(pre|break-spaces)/i.test(styleOf(el));
  const parts = Array.from(doc.body.children).filter((el) => el.textContent.trim());
  return parts.length > 0 && parts.every((el) => isMonospace(el) && keepsSpaces(el));
}

/** Repair the HTML other apps produce, so Obsidian's own converter gets clean input. */
function cleanHtml(doc) {
  fixWordLists(doc);
  doc.querySelectorAll('script, style, button, svg, meta, title').forEach((el) => el.remove());
  doc.querySelectorAll('b[id^="docs-internal-guid"], o\\:p').forEach(unwrap);
  doc.querySelectorAll('pre').forEach(fixCode);
  doc.querySelectorAll('span[style]').forEach(fixStyledText);
  fixLists(doc);
  doc.querySelectorAll('table').forEach(fixTable);
  escapeTagLikeText(doc);
}

/** Rebuild Word's fake lists (styled paragraphs) as real ones. */
function fixWordLists(doc) {
  const isItem = (el) => el?.tagName === 'P' && /mso-list:\s*l\d+ level\d+/i.test(styleOf(el));
  const firstItems = Array.from(doc.querySelectorAll('p')).filter((p) => isItem(p) && !isItem(p.previousElementSibling));

  firstItems.forEach((first) => {
    const items = [];
    for (let p = first; isItem(p); p = p.nextElementSibling) items.push(p);

    const holder = doc.createElement('div');
    first.before(holder);
    const open = []; // the lists we are inside, outermost first
    const innermost = () => open[open.length - 1];

    items.forEach((p) => {
      const level = Number(/level(\d+)/i.exec(styleOf(p))[1]);
      const marker = Array.from(p.querySelectorAll('span')).find((span) => /mso-list:\s*ignore/i.test(styleOf(span)));
      const isNumbered = /^\s*\w+[.)]/.test(marker?.textContent ?? '');
      marker?.remove();

      while (open.length && innermost().level > level) open.pop();
      if (!open.length || innermost().level < level) {
        const list = doc.createElement(isNumbered ? 'ol' : 'ul');
        (innermost()?.list.lastElementChild ?? holder).append(list);
        open.push({ level, list });
      }
      innermost().list.append(moveInto('li', p));
      p.remove();
    });
  });
}

/** Turn line elements inside code into real line breaks. */
function fixCode(pre) {
  pre.querySelectorAll('br').forEach((br) => br.replaceWith('\n'));
  pre.querySelectorAll('div, p, li').forEach((el) => {
    if (el.nextSibling && !el.textContent.endsWith('\n')) el.append('\n');
  });
  const code = pre.querySelector('code');
  if (code?.children.length) code.textContent = code.textContent;
}

const TEXT_STYLES = [
  { style: /font-weight:\s*(bold|[6-9]00)/i, tag: 'strong', unlessInside: 'strong, b, th, h1, h2, h3, h4, h5, h6' },
  { style: /font-style:\s*italic/i, tag: 'em', unlessInside: 'em, i' },
  { style: /text-decoration[^;]*line-through/i, tag: 'del', unlessInside: 'del, s' },
];

/** Google Docs has bold, italic and strikethrough only as styles. */
function fixStyledText(span) {
  if (span.closest('pre, code') || !span.textContent.trim()) return;
  TEXT_STYLES.forEach(({ style, tag, unlessInside }) => {
    if (style.test(styleOf(span)) && !span.closest(unlessInside)) span.append(moveInto(tag, span));
  });
}

/** Put nested lists inside their item, and drop paragraph gaps between items. */
function fixLists(doc) {
  doc.querySelectorAll('ul > ul, ul > ol, ol > ul, ol > ol').forEach((list) => {
    const item = list.previousElementSibling;
    if (item?.tagName === 'LI') item.append(list);
  });
  doc.querySelectorAll('li').forEach((li) => {
    const paragraphs = Array.from(li.children).filter((el) => el.tagName === 'P');
    if (paragraphs.length === 1) unwrap(paragraphs[0]);
  });
}

/** Flatten cells to one line, and use the first row as the header when there is none. */
function fixTable(table) {
  const doc = table.ownerDocument;
  const cells = table.querySelectorAll('td, th');
  if (cells.length < 2) return;

  cells.forEach((cell) => {
    const blocks = Array.from(cell.children).filter((el) => ['P', 'DIV'].includes(el.tagName));
    blocks.slice(0, -1).forEach((el) => el.append(doc.createElement('br')));
    blocks.forEach(unwrap);
  });

  const firstRow = table.rows[0];
  if (!firstRow || table.tHead || firstRow.querySelector('th')) return;
  Array.from(firstRow.cells).forEach((td) => td.replaceWith(moveInto('th', td)));
  const head = doc.createElement('thead');
  head.append(firstRow);
  table.prepend(head);
}

/** Text like <ip> would vanish as an unknown tag. */
function escapeTagLikeText(doc) {
  const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT);
  while (walker.nextNode()) {
    const node = walker.currentNode;
    if (!node.parentElement.closest('pre, code')) node.data = node.data.replace(/<(?=[a-z/!])/gi, '\\<');
  }
}

// ---------------------------------------------------------------------------
// 6. ImageStore
// ---------------------------------------------------------------------------

const IMAGE_LINK = /!\[\[(?<wikiPath>[^\]|]+)(?<wikiLabel>(?:\|[^\]]*)?)\]\]|!\[(?<label>[^\]]*)\]\((?<path>[^)]+)\)/g;
const NOTE_IMAGE_NAME = /^(.+)-\d{2,}(-edited(-\d+)?)?$/;

function pickFiles({ multiple, accept = '' }) {
  return new Promise((resolve) => {
    const input = createEl('input', { type: 'file' });
    input.accept = accept;
    input.multiple = multiple;
    input.onchange = () => resolve(Array.from(input.files));
    input.click();
  });
}

/**
 * Images are named after their note: Lame-01.png, Lame-02.png.
 * An edited copy keeps the name of its source: Lame-01-edited.png.
 */
class ImageStore {
  constructor(app) { this.app = app; }

  /** Save image data for a note. Pass the source image when saving an edited copy. */
  async save(extension, data, note, source) {
    return this.app.vault.createBinary(await this.freePath(extension, note, source), data);
  }

  /** Save a picked, pasted or dropped file for a note. */
  async saveFile(file, note) {
    return this.save(imageExtension(file.name, file.type), await file.arrayBuffer(), note);
  }

  /** Save a file for a note and return the link to it. */
  async addFile(file, note) { return this.link(await this.saveFile(file, note), note); }

  /** One by one, because each name depends on the files that are already there. */
  async addFiles(files, note) {
    const links = [];
    for (const file of files) links.push(await this.addFile(file, note));
    return links;
  }

  link(image, note, caption = '', width = '') {
    const link = this.app.fileManager.generateMarkdownLink(image, note?.path ?? '', '', joinLabel(caption, width));
    return link.startsWith('!') ? link : '!' + link;
  }

  /** True when an image is named after a note that exists, so dated screenshot names do not count. */
  hasNoteName(image) {
    const base = NOTE_IMAGE_NAME.exec(image.basename)?.[1];
    return !!base && this.app.vault.getMarkdownFiles().some((note) => slug(note.basename) === base);
  }

  async freePath(extension, note, source) {
    const attachment = await this.app.fileManager.getAvailablePathForAttachment(`image.${extension}`, note?.path);
    const folder = attachment.slice(0, attachment.lastIndexOf('/') + 1);
    const nameFor = source && this.hasNoteName(source) ? this.editedNames(source) : this.noteNames(note);

    // Compare without the extension, so Lame-01.png and Lame-01.jpg never both exist. Look in every
    // folder, because short links like ![[Lame-01.png]] find an image by its name only.
    const images = this.app.vault.getFiles().filter((file) => isImageType(file.extension));
    const taken = new Set(images.map((file) => file.basename.toLowerCase()));
    let n = 1;
    while (taken.has(nameFor(n).toLowerCase())) n++;
    return `${folder}${nameFor(n)}.${extension}`;
  }

  noteNames(note) {
    const base = slug(note?.basename ?? 'image');
    return (n) => `${base}-${String(n).padStart(2, '0')}`;
  }

  editedNames(source) {
    const base = source.basename.replace(/-edited(-\d+)?$/, '');
    return (n) => `${base}-edited${n > 1 ? '-' + n : ''}`;
  }

  /** Rename the images already used in a note. Obsidian updates the links. */
  async cleanNames(note) {
    if (!note) return;
    const embeds = this.app.metadataCache.getFileCache(note)?.embeds ?? [];
    const files = embeds.map((embed) => this.app.metadataCache.getFirstLinkpathDest(embed.link.split('#')[0], note.path));
    const images = new Set(files.filter((file) => file && isImageType(file.extension) && !this.hasNoteName(file)));

    for (const image of images) {
      await this.app.fileManager.renameFile(image, await this.freePath(imageExtension(image.name), note));
    }
    new Notice(images.size ? `Renamed ${plural(images.size, 'image')}` : 'Image names are already clean');
  }

  /** Find the link in the note's text that a displayed picture comes from. */
  find(view, picture) {
    const { editor } = view;
    const embed = picture.closest('.image-embed') ?? picture;
    const { line, ch } = editor.offsetToPos(editor.cm.posAtDOM(embed));
    const match = [...editor.getLine(line).matchAll(IMAGE_LINK)]
      .find((m) => m.index <= ch && ch <= m.index + m[0].length);
    if (!match) return null;

    const { wikiPath, wikiLabel, label, path: markdownPath } = match.groups;
    const isWiki = wikiPath !== undefined;
    const path = isWiki ? wikiPath : markdownPath;
    const parts = (isWiki ? wikiLabel.slice(1) : label).split('|').filter(Boolean);
    const width = isWidth(parts[parts.length - 1] ?? '') ? parts.pop().split('x')[0] : '';
    return {
      line,
      ch: match.index,
      raw: match[0],
      isWiki,
      path,
      caption: parts.join('|'),
      width,
      file: this.resolve(path, isWiki, view.file),
      src: picture.src,
    };
  }

  resolve(path, isWiki, note) {
    if (/^[a-z]+:\/\//i.test(path)) return null; // on the web
    let linkPath = path;
    if (!isWiki) {
      try { linkPath = decodeURIComponent(path); } catch { /* not encoded: use it as written */ }
    }
    return this.app.metadataCache.getFirstLinkpathDest(linkPath, note?.path ?? '');
  }
}

// ---------------------------------------------------------------------------
// 7. Clipboard
// ---------------------------------------------------------------------------

/** Keeps the structure of whatever is pasted, dropped or copied. */
class Clipboard {
  constructor(app, images) {
    this.app = app;
    this.images = images;
    this.pasteRaw = false;
    this.copyingCode = false;
  }

  register(plugin) {
    const { workspace } = this.app;
    plugin.registerEvent(workspace.on('editor-paste', (e, editor, info) => this.onPaste(e, editor, info)));
    plugin.registerEvent(workspace.on('editor-drop', (e, editor, info) => this.onImages(e, e.dataTransfer, editor, info)));

    // Ctrl+Shift+V always pastes the raw text, untouched.
    plugin.registerDomEvent(document, 'keydown', (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'v') this.pasteRaw = e.shiftKey;
    }, { capture: true });

    // Look at the selection before the editor handles the event, because cutting removes it.
    ['copy', 'cut'].forEach((type) => {
      plugin.registerDomEvent(document, type, () => { this.copyingCode = this.isCodeSelected(); }, { capture: true });
      plugin.registerDomEvent(document, type, (e) => this.onCopied(e));
    });
  }

  onPaste(e, editor, info) {
    const raw = this.pasteRaw;
    this.pasteRaw = false;
    const data = e.clipboardData;
    if (e.defaultPrevented || !data) return;
    this.onImages(e, data, editor, info);
    if (e.defaultPrevented || raw || e.target?.closest?.('.cm-table-widget, .table-cell-wrapper')) return;

    const text = normalizeText(data.getData('text/plain'));
    const block = findCodeAround(editor, editor.getCursor('from').line);
    if (block) {
      if (!text) return;
      e.preventDefault();
      editor.replaceSelection(text.replace(/\n/g, '\n' + block.indent));
      return;
    }
    const markdown = clipboardToMarkdown(text, data.getData('text/html'));
    if (!markdown) return;
    e.preventDefault();
    insertMarkdown(editor, markdown);
  }

  /** Pasted and dropped images get a clean name too. Anything else is left to Obsidian. */
  async onImages(e, data, editor, info) {
    const files = Array.from(data?.files ?? []);
    if (e.defaultPrevented || !info?.file || !files.length) return;
    if (!files.every((file) => file.type.startsWith('image/')) || data.getData('text/plain')) return;
    e.preventDefault();
    try {
      const links = await this.images.addFiles(files, info.file);
      editor.replaceSelection(links.join('\n\n'));
    } catch (error) {
      reportError('Could not save the image', error);
    }
  }

  isCodeSelected() {
    const editor = this.app.workspace.activeEditor?.editor;
    if (!editor?.hasFocus() || !editor.somethingSelected()) return false;
    const first = findCodeAround(editor, editor.getCursor('from').line);
    const last = findCodeAround(editor, editor.getCursor('to').line);
    return !!first && !!last && first.line === last.line;
  }

  /** Code copied out of a block keeps its spaces in Word, mail and similar apps. */
  onCopied(e) {
    const text = this.copyingCode && e.clipboardData?.getData('text/plain');
    this.copyingCode = false;
    if (!text) return;
    const pre = createEl('pre');
    pre.createEl('code', { text });
    e.clipboardData.setData('text/html', OBSIDIAN_HTML + pre.outerHTML);
  }
}

// ---------------------------------------------------------------------------
// 8. Dialogs
// ---------------------------------------------------------------------------

/** A window with a title. Subclasses fill it in build(). */
class Dialog extends Modal {
  constructor(app, title, cssClass) {
    super(app);
    this.titleEl.setText(title);
    this.modalEl.addClass('wy-modal');
    if (cssClass) this.modalEl.addClass(cssClass);
  }

  onOpen() { return this.build(); }

  onClose() { this.contentEl.empty(); }

  /** A row with a text field. Returns the field. */
  textRow(name, value, onChange, placeholder = '') {
    let input;
    new Setting(this.contentEl).setName(name).addText((field) => {
      input = field.inputEl;
      field.setPlaceholder(placeholder).setValue(value).onChange(onChange);
    });
    return input;
  }

  /** A row with a drop-down list. `options` maps each value to its label. */
  choiceRow(name, options, value, onChange) {
    new Setting(this.contentEl).setName(name).addDropdown((list) => {
      options.forEach((label, option) => list.addOption(option, label));
      list.setValue(value).onChange(onChange);
    });
  }

  /** The main button. Pressing Enter in any field does the same. */
  submitRow(label, run) {
    new Setting(this.contentEl).addButton((button) => button.setButtonText(label).setCta().onClick(run));
    onEnter(this.contentEl, run);
  }
}

class TableDialog extends Dialog {
  constructor(app, onPick) {
    super(app, 'Table', 'wy-table-modal');
    this.onPick = onPick;
  }

  build() {
    const SIZE = 8;
    const grid = this.contentEl.createDiv('wy-grid');
    const label = this.contentEl.createDiv({ cls: 'wy-label', text: 'Choose a size' });
    const cells = [];
    for (let row = 1; row <= SIZE; row++) {
      for (let column = 1; column <= SIZE; column++) {
        const el = grid.createDiv('wy-cell');
        cells.push({ el, row, column });
        el.onmouseenter = () => {
          cells.forEach((cell) => cell.el.toggleClass('is-on', cell.row <= row && cell.column <= column));
          label.setText(`${column} columns, ${row} rows`);
        };
        el.onclick = () => { this.close(); this.onPick(row, column); };
      }
    }
  }
}

class LinkDialog extends Dialog {
  constructor(app, text, url, onSave) {
    super(app, 'Link');
    this.text = text;
    this.url = url;
    this.onSave = onSave;
  }

  build() {
    this.textRow('Text', this.text, (value) => { this.text = value; });
    const address = this.textRow('Address', this.url, (value) => { this.url = value; }, 'https://');
    this.submitRow('Save', () => this.save());
    focusSoon(address);
  }

  save() {
    const url = this.url.trim();
    if (!url) return;
    this.close();
    this.onSave(this.text.trim() || url, url);
  }
}

class DiscardDialog extends Dialog {
  constructor(app, onDiscard) {
    super(app, 'Discard your image edits?');
    this.onDiscard = onDiscard;
  }

  build() {
    new Setting(this.contentEl)
      .addButton((button) => button.setButtonText('Keep editing').setCta().onClick(() => this.close()))
      .addButton((button) => button.setButtonText('Discard').onClick(() => { this.close(); this.onDiscard(); }));
  }
}

// ---------------------------------------------------------------------------
// 9. Drawing
// ---------------------------------------------------------------------------

const FONT = '"Segoe UI", sans-serif';
const COLORS = ['#e03131', '#f08c00', '#ffd43b', '#2f9e44', '#1971c2', '#000000', '#ffffff'];
const LIGHT_COLORS = ['#ffd43b', '#ffffff'];
const TEXT_SCALE = 6; // text height for each step of the size slider

function newCanvas(width, height) {
  const canvas = createEl('canvas');
  canvas.width = Math.max(1, Math.round(width));
  canvas.height = Math.max(1, Math.round(height));
  return canvas;
}

/** Draw a picture, video frame or canvas onto a new canvas. */
function copyToCanvas(source, width, height) {
  const canvas = newCanvas(width, height);
  canvas.getContext('2d').drawImage(source, 0, 0, canvas.width, canvas.height);
  return canvas;
}

const canvasToBlob = (canvas, type, quality) =>
  new Promise((resolve) => { canvas.toBlob(resolve, type, quality); });

function boxBetween(a, b) {
  return { x: Math.min(a.x, b.x), y: Math.min(a.y, b.y), w: Math.abs(b.x - a.x), h: Math.abs(b.y - a.y) };
}

function strokeThrough(g, points) {
  g.moveTo(points[0].x, points[0].y);
  points.slice(1).forEach((p) => g.lineTo(p.x, p.y));
  g.stroke();
}

/** Edits that give the image a new size or direction. Each returns a new canvas. */
const TRANSFORMS = {
  crop: (canvas, { x, y, w, h }) => redraw(canvas, w, h, (g) => g.translate(-x, -y)),
  rotate: (canvas, { right }) => redraw(canvas, canvas.height, canvas.width, (g) => {
    if (right) g.translate(canvas.height, 0);
    else g.translate(0, canvas.width);
    g.rotate(right ? Math.PI / 2 : -Math.PI / 2);
  }),
  flip: (canvas, { vertical }) => redraw(canvas, canvas.width, canvas.height, (g) => {
    if (vertical) { g.translate(0, canvas.height); g.scale(1, -1); }
    else { g.translate(canvas.width, 0); g.scale(-1, 1); }
  }),
};

function redraw(canvas, width, height, transform) {
  const next = newCanvas(width, height);
  const g = next.getContext('2d');
  transform(g);
  g.drawImage(canvas, 0, 0);
  return next;
}

/** Edits drawn on top of the image. The color, line width and round ends are already set. */
const SHAPES = {
  pen: (g, { points }) => strokeThrough(g, points),

  marker(g, { points, size }) {
    g.globalCompositeOperation = 'multiply';
    g.globalAlpha = 0.5;
    g.lineWidth = size * 5;
    g.lineCap = 'butt';
    strokeThrough(g, points);
  },

  line: (g, { a, b }) => strokeThrough(g, [a, b]),

  arrow(g, { a, b, size }) {
    const angle = Math.atan2(b.y - a.y, b.x - a.x);
    const head = Math.min(size * 5, Math.hypot(b.x - a.x, b.y - a.y));
    const behindTip = (turn, distance) => ({
      x: b.x - Math.cos(angle + turn) * distance,
      y: b.y - Math.sin(angle + turn) * distance,
    });
    strokeThrough(g, [a, behindTip(0, head * 0.7)]);

    const left = behindTip(-0.45, head);
    const right = behindTip(0.45, head);
    g.beginPath();
    g.moveTo(b.x, b.y);
    g.lineTo(left.x, left.y);
    g.lineTo(right.x, right.y);
    g.closePath();
    g.fill();
  },

  rect(g, { a, b }) {
    const { x, y, w, h } = boxBetween(a, b);
    g.lineJoin = 'miter';
    g.strokeRect(x, y, w, h);
  },

  ellipse(g, { a, b }) {
    const { x, y, w, h } = boxBetween(a, b);
    g.ellipse(x + w / 2, y + h / 2, w / 2, h / 2, 0, 0, Math.PI * 2);
    g.stroke();
  },

  redact(g, { a, b }) {
    const { x, y, w, h } = boxBetween(a, b);
    g.fillStyle = '#000';
    g.fillRect(Math.floor(x), Math.floor(y), Math.ceil(w) + 1, Math.ceil(h) + 1);
  },

  pixelate(g, { a, b, size }, canvas) {
    const box = boxBetween(a, b);
    const x = Math.floor(box.x);
    const y = Math.floor(box.y);
    const w = Math.min(canvas.width - x, Math.ceil(box.w));
    const h = Math.min(canvas.height - y, Math.ceil(box.h));
    if (w < 1 || h < 1) return;

    // Shrink the area, then stretch it back without smoothing.
    const block = Math.max(8, size * 4);
    const small = newCanvas(Math.ceil(w / block), Math.ceil(h / block));
    small.getContext('2d').drawImage(canvas, x, y, w, h, 0, 0, small.width, small.height);
    g.imageSmoothingEnabled = false;
    g.drawImage(small, 0, 0, small.width, small.height, x, y, w, h);
  },

  text(g, { a, text, size }) {
    g.font = `600 ${size * TEXT_SCALE}px ${FONT}`;
    g.textBaseline = 'middle';
    g.fillText(text, a.x, a.y);
  },

  step(g, { a, n, color, size }) {
    const radius = size * 4;
    g.arc(a.x, a.y, radius, 0, Math.PI * 2);
    g.fill();
    g.fillStyle = LIGHT_COLORS.includes(color) ? '#000' : '#fff';
    g.font = `700 ${radius * 1.1}px ${FONT}`;
    g.textAlign = 'center';
    g.textBaseline = 'middle';
    g.fillText(String(n), a.x, a.y + radius * 0.05);
  },
};

/** Apply one edit. Returns the same canvas, or a new one when the edit transforms it. */
function applyEdit(canvas, edit) {
  const transform = TRANSFORMS[edit.type];
  if (transform) return transform(canvas, edit);

  const g = canvas.getContext('2d');
  g.save();
  g.strokeStyle = edit.color;
  g.fillStyle = edit.color;
  g.lineWidth = edit.size;
  g.lineCap = 'round';
  g.lineJoin = 'round';
  g.beginPath();
  SHAPES[edit.type](g, edit, canvas);
  g.restore();
  return canvas;
}

// ---------------------------------------------------------------------------
// 10. ImageDialog
// ---------------------------------------------------------------------------

const TOOLS = [
  { id: 'crop', icon: 'crop', label: 'Crop' },
  { id: 'pen', icon: 'pencil', label: 'Pen' },
  { id: 'marker', icon: 'highlighter', label: 'Highlighter' },
  { id: 'line', icon: 'minus', label: 'Line' },
  { id: 'arrow', icon: 'move-up-right', label: 'Arrow' },
  { id: 'rect', icon: 'square', label: 'Box' },
  { id: 'ellipse', icon: 'circle', label: 'Circle' },
  { id: 'text', icon: 'type', label: 'Text' },
  { id: 'step', icon: 'list-ordered', label: 'Numbered step' },
  { id: 'pixelate', icon: 'layout-grid', label: 'Pixelate' },
  { id: 'redact', icon: 'square-x', label: 'Black out' },
];
const FREEHAND = ['pen', 'marker'];
const NO_ADJUST = { brightness: 100, contrast: 100, gray: false, invert: false };
const STAGE_PADDING = 22; // space kept around the image, borders included

/**
 * The image editor. The original picture is never changed: `state` holds the list of edits
 * and the color adjustments, and every change replays them. Undo just goes back one state.
 */
class ImageDialog extends Dialog {
  /** `image` is the result of ImageStore.find(). */
  constructor(app, images, view, image, { focusCaption }) {
    super(app, 'Image', 'wy-image-modal');
    this.images = images;
    this.view = view;
    this.image = image;
    this.focusCaption = focusCaption;

    this.caption = image.caption;
    this.width = image.width;
    this.state = { edits: [], adjust: NO_ADJUST };
    this.past = [];
    this.future = [];
    this.selection = null; // the area marked for cropping

    this.tool = 'arrow';
    this.color = COLORS[0];
    this.size = 4;
    this.zoom = 1;
  }

  async build() {
    const { file, src } = this.image;
    if (file && DRAWABLE_TYPES.includes(file.extension.toLowerCase())) {
      try {
        this.original = await this.load(file);
      } catch {
        new Notice('Could not open this image');
        this.close();
        return;
      }
      this.buildTools();
      this.buildOptions();
      this.buildStage();
      this.bindKeys();
      this.rebuild();
      this.setTool(this.tool);
      this.syncControls();
    } else {
      this.contentEl.createDiv('wy-stage').createEl('img', { attr: { src } });
    }
    this.buildCaption();
    this.buildFooter();
  }

  async load(file) {
    const url = URL.createObjectURL(new Blob([await this.app.vault.readBinary(file)]));
    try {
      const picture = new Image();
      picture.src = url;
      await picture.decode();
      return copyToCanvas(picture, picture.naturalWidth, picture.naturalHeight);
    } finally {
      URL.revokeObjectURL(url);
    }
  }

  // --- Layout ---

  buildTools() {
    const bar = this.contentEl.createDiv('wy-bar wy-tools');
    const gap = () => bar.createDiv('wy-gap');

    this.toolButtons = TOOLS.map(({ id, icon, label }) => ({ id, el: iconButton(bar, icon, label, () => this.setTool(id)) }));
    gap();
    iconButton(bar, 'rotate-ccw', 'Rotate left', () => this.addEdit({ type: 'rotate', right: false }));
    iconButton(bar, 'rotate-cw', 'Rotate right', () => this.addEdit({ type: 'rotate', right: true }));
    iconButton(bar, 'flip-horizontal', 'Flip left to right', () => this.addEdit({ type: 'flip', vertical: false }));
    iconButton(bar, 'flip-vertical', 'Flip top to bottom', () => this.addEdit({ type: 'flip', vertical: true }));
    gap();
    this.undoButton = iconButton(bar, 'undo-2', 'Undo', () => this.undo());
    this.redoButton = iconButton(bar, 'redo-2', 'Redo', () => this.redo());
    gap();
    iconButton(bar, 'zoom-out', 'Zoom out', () => this.setZoom(this.zoom / 1.25));
    iconButton(bar, 'zoom-in', 'Zoom in', () => this.setZoom(this.zoom * 1.25));
    iconButton(bar, 'maximize', 'Fit', () => this.setZoom(1));
  }

  buildOptions() {
    const options = this.contentEl.createDiv('wy-options');
    this.buildColors(options);

    const field = (name, type) => options.createEl('label', { text: name }).createEl('input', { type });
    const slider = (name, min, max, value) => Object.assign(field(name, 'range'), { min, max, value });

    const size = slider('Size', 1, 15, this.size);
    size.oninput = () => { this.size = Number(size.value); };

    // Dragging only previews. Letting go records one undo step.
    const adjustSlider = (name, key) => {
      const el = slider(name, 30, 200, NO_ADJUST[key]);
      el.oninput = () => this.rebuild({ ...this.state.adjust, [key]: Number(el.value) });
      el.onchange = () => this.setAdjust(key, Number(el.value));
      return el;
    };
    const adjustToggle = (name, key) => {
      const el = field(name, 'checkbox');
      el.onchange = () => this.setAdjust(key, el.checked);
      return el;
    };
    this.adjustInputs = {
      brightness: adjustSlider('Brightness', 'brightness'),
      contrast: adjustSlider('Contrast', 'contrast'),
      gray: adjustToggle('Gray', 'gray'),
      invert: adjustToggle('Invert', 'invert'),
    };
  }

  buildColors(parent) {
    const swatches = COLORS.map((color) => {
      const el = iconButton(parent, null, color, () => pick(color), 'wy-swatch');
      el.style.setProperty('--swatch', color);
      return { color, el };
    });
    const custom = parent.createEl('input', { type: 'color', attr: { 'aria-label': 'Custom color' } });
    const pick = (color) => {
      this.color = color;
      custom.value = color;
      swatches.forEach((swatch) => swatch.el.toggleClass('is-on', swatch.color === color));
    };
    custom.oninput = () => pick(custom.value);
    pick(this.color);
  }

  buildStage() {
    this.stage = this.contentEl.createDiv('wy-stage wy-edit-stage');
    this.holder = this.stage.createDiv('wy-holder');
    this.canvas = this.holder.createEl('canvas');
    this.stage.addEventListener('wheel', (e) => {
      if (!e.ctrlKey) return;
      e.preventDefault();
      this.setZoom(e.deltaY < 0 ? this.zoom * 1.1 : this.zoom / 1.1);
    }, { passive: false });
    this.bindPointer();
  }

  buildCaption() {
    const row = this.contentEl.createEl('label', { cls: 'wy-caption', text: 'Caption' });
    const input = row.createEl('input', { type: 'text', attr: { placeholder: 'Shown under the image' } });
    input.value = this.caption;
    input.oninput = () => { this.caption = cleanCaption(input.value); };
    onEnter(input, () => this.save());
    if (this.focusCaption) focusSoon(input);
  }

  buildFooter() {
    const footer = this.contentEl.createDiv('wy-foot');
    const button = (text, onClick, cls) => {
      const el = footer.createEl('button', { text, cls });
      el.onclick = onClick;
      return el;
    };
    if (this.original) {
      this.cropButton = button('Apply crop', () => this.applyCrop());
      this.cropButton.hide();
      button('Copy', () => this.copy());
    }
    button('Replace', () => this.replace());
    button('Remove', () => this.writeLink(''));

    const label = footer.createEl('label', { cls: 'wy-width', text: 'Width in note' });
    const width = label.createEl('input', { type: 'number', attr: { min: '20', placeholder: 'full' } });
    width.value = this.width;
    width.oninput = () => {
      const pixels = Number(width.value);
      this.width = pixels > 0 ? String(Math.round(pixels)) : '';
    };
    button('Save', () => this.save(), 'mod-cta');
  }

  bindKeys() {
    const shortcut = (modifiers, key, run) => this.scope.register(modifiers, key, (e) => {
      const isTyping = e.target instanceof HTMLInputElement && ['text', 'number'].includes(e.target.type);
      if (isTyping) return true;
      run();
      return false;
    });
    shortcut(['Mod'], 'z', () => this.undo());
    shortcut(['Mod'], 'y', () => this.redo());
    shortcut(['Mod', 'Shift'], 'z', () => this.redo());
  }

  // --- Edits and undo ---

  get isEdited() {
    const { edits, adjust } = this.state;
    return edits.length > 0 || Object.keys(NO_ADJUST).some((key) => adjust[key] !== NO_ADJUST[key]);
  }

  addEdit(edit) { this.commit({ ...this.state, edits: [...this.state.edits, edit] }); }

  setAdjust(key, value) { this.commit({ ...this.state, adjust: { ...this.state.adjust, [key]: value } }); }

  commit(state) {
    this.past.push(this.state);
    this.future = [];
    this.show(state);
  }

  undo() {
    if (!this.past.length) return;
    this.future.push(this.state);
    this.show(this.past.pop());
  }

  redo() {
    if (!this.future.length) return;
    this.past.push(this.state);
    this.show(this.future.pop());
  }

  show(state) {
    this.state = state;
    this.selection = null;
    this.rebuild();
    this.syncControls();
  }

  syncControls() {
    const { adjust } = this.state;
    this.undoButton.disabled = !this.past.length;
    this.redoButton.disabled = !this.future.length;
    this.adjustInputs.brightness.value = adjust.brightness;
    this.adjustInputs.contrast.value = adjust.contrast;
    this.adjustInputs.gray.checked = adjust.gray;
    this.adjustInputs.invert.checked = adjust.invert;
    this.syncCropButton();
  }

  // The footer is built after the first draw, so the button may not exist yet.
  syncCropButton() { this.cropButton?.toggle(!!this.selection); }

  setTool(id) {
    this.tool = id;
    this.selection = null;
    this.toolButtons.forEach((button) => button.el.toggleClass('is-on', button.id === id));
    this.syncCropButton();
    this.draw();
  }

  applyCrop() {
    const area = this.selection;
    if (area && area.w > 0 && area.h > 0) this.addEdit({ type: 'crop', ...area });
  }

  // --- Showing the image ---

  /**
   * Replay every edit on the original, so undo never loses quality. Drawing only the newest edit
   * on top would be quicker, but smooths edges differently, so undo would change a few pixels.
   */
  rebuild(adjust = this.state.adjust) {
    const base = newCanvas(this.original.width, this.original.height);
    const g = base.getContext('2d');
    g.filter = [
      `brightness(${adjust.brightness}%)`,
      `contrast(${adjust.contrast}%)`,
      `grayscale(${adjust.gray ? 1 : 0})`,
      `invert(${adjust.invert ? 1 : 0})`,
    ].join(' ');
    g.drawImage(this.original, 0, 0);
    g.filter = 'none';
    this.result = this.state.edits.reduce(applyEdit, base);
    this.draw();
  }

  /** Show the result, plus the shape being drawn right now, if any. */
  draw(unfinishedEdit) {
    const { canvas, result } = this;
    if (canvas.width !== result.width || canvas.height !== result.height) {
      canvas.width = result.width;
      canvas.height = result.height;
      this.setZoom(this.zoom);
    }
    const g = canvas.getContext('2d');
    g.clearRect(0, 0, canvas.width, canvas.height);
    g.drawImage(result, 0, 0);
    if (unfinishedEdit) applyEdit(canvas, unfinishedEdit);
    if (this.selection) this.drawSelection(g, this.selection);
  }

  drawSelection(g, { x, y, w, h }) {
    g.fillStyle = 'rgba(0,0,0,.55)';
    g.fillRect(0, 0, this.canvas.width, this.canvas.height);
    if (w > 0 && h > 0) g.drawImage(this.result, x, y, w, h, x, y, w, h);
    g.strokeStyle = '#fff';
    g.lineWidth = this.pixelRatio();
    g.strokeRect(x, y, w, h);
  }

  setZoom(zoom) {
    this.zoom = clamp(zoom, 0.25, 8);
    const { width, height } = this.canvas;
    const fit = Math.min(
      1,
      (this.stage.offsetWidth - STAGE_PADDING) / width,
      (this.stage.offsetHeight - STAGE_PADDING) / height,
    );
    this.canvas.style.width = `${Math.max(1, width * fit * this.zoom)}px`;
  }

  /** Image pixels per screen pixel, so tools look the same size on any image. */
  pixelRatio() {
    return this.canvas.width / (this.canvas.getBoundingClientRect().width || this.canvas.width);
  }

  // --- Drawing with the mouse ---

  pointAt(e) {
    const { canvas } = this;
    const box = canvas.getBoundingClientRect();
    return {
      x: clamp((e.clientX - box.left) * canvas.width / box.width, 0, canvas.width),
      y: clamp((e.clientY - box.top) * canvas.height / box.height, 0, canvas.height),
    };
  }

  bindPointer() {
    const { canvas } = this;
    let edit = null; // the edit being drawn

    canvas.onpointerdown = (e) => {
      if (e.button !== 0) return;
      const start = this.pointAt(e);
      const base = { type: this.tool, color: this.color, size: this.size * this.pixelRatio(), a: start };
      if (this.tool === 'text') {
        e.preventDefault();
        this.askText(base, e);
      } else if (this.tool === 'step') {
        const steps = this.state.edits.filter((other) => other.type === 'step').length;
        this.addEdit({ ...base, n: steps + 1 });
      } else {
        edit = { ...base, b: start, points: [start] };
        canvas.setPointerCapture(e.pointerId);
      }
    };

    canvas.onpointermove = (e) => {
      if (!edit) return;
      edit.b = this.pointAt(e);
      if (edit.type === 'crop') {
        this.selection = this.cropArea(edit);
        this.draw();
        return;
      }
      if (FREEHAND.includes(edit.type)) edit.points.push(edit.b);
      this.draw(edit);
    };

    canvas.onpointerup = () => {
      if (!edit) return;
      const done = edit;
      edit = null;
      const distance = Math.hypot(done.b.x - done.a.x, done.b.y - done.a.y);
      const isClick = distance < 3 * this.pixelRatio() && done.points.length < 3;
      if (done.type === 'crop') {
        if (isClick) this.selection = null;
        this.syncCropButton();
        this.draw();
      } else if (isClick) {
        this.draw();
      } else {
        this.addEdit(done);
      }
    };

    canvas.onpointercancel = () => { edit = null; this.draw(); };
  }

  /** The dragged area in whole pixels. */
  cropArea({ a, b }) {
    const round = (point) => ({ x: Math.round(point.x), y: Math.round(point.y) });
    return boxBetween(round(a), round(b));
  }

  /** Type text straight onto the image. Enter keeps it, Escape drops it. */
  askText(edit, e) {
    this.finishText();
    const box = this.holder.getBoundingClientRect();
    const input = this.holder.createEl('input', { type: 'text', cls: 'wy-text' });
    Object.assign(input.style, {
      left: `${e.clientX - box.left}px`,
      top: `${e.clientY - box.top}px`,
      color: edit.color,
      fontSize: `${edit.size * TEXT_SCALE / this.pixelRatio()}px`,
    });

    let isDone = false; // removing the input also fires blur
    const finish = (keep) => {
      if (isDone) return;
      isDone = true;
      const text = input.value.trim();
      input.remove();
      if (keep && text) this.addEdit({ ...edit, text });
    };
    input.onkeydown = (key) => {
      if (key.isComposing || !['Enter', 'Escape'].includes(key.key)) return;
      key.preventDefault();
      key.stopPropagation();
      finish(key.key === 'Enter');
    };
    input.onblur = () => finish(true);
    input.focus();
  }

  finishText() { this.holder?.querySelector('.wy-text')?.blur(); }

  // --- Saving ---

  async copy() {
    try {
      await navigator.clipboard.write([new ClipboardItem({ 'image/png': await canvasToBlob(this.result, 'image/png') })]);
      new Notice('Image copied');
    } catch {
      new Notice('Could not copy the image');
    }
  }

  async replace() {
    const [picked] = await pickFiles({ multiple: false, accept: 'image/*' });
    if (picked) this.writeLink(this.linkTo(await this.images.saveFile(picked, this.view.file)));
  }

  async save() {
    if (this.isSaving) return;
    this.isSaving = true;
    try {
      this.finishText();
      const hasNewPicture = this.original && this.isEdited;
      this.writeLink(hasNewPicture ? this.linkTo(await this.saveCopy()) : this.updatedLink());
    } catch (error) {
      reportError('Could not save this image', error);
    } finally {
      this.isSaving = false;
    }
  }

  /** Save the edited picture as a new file. The original stays as it is. */
  async saveCopy() {
    const { file } = this.image;
    const oldExtension = file.extension.toLowerCase();
    const extension = oldExtension === 'bmp' ? 'png' : oldExtension; // browsers cannot write bmp
    const mimeType = { jpg: 'image/jpeg', jpeg: 'image/jpeg', webp: 'image/webp' }[extension] ?? 'image/png';
    const blob = await canvasToBlob(this.result, mimeType, 0.95);
    if (!blob) throw new Error('empty image');
    return this.images.save(extension, await blob.arrayBuffer(), this.view.file, file);
  }

  linkTo(file) { return this.images.link(file, this.view.file, this.caption, this.width); }

  /** The same link with the new caption and width. */
  updatedLink() {
    const { isWiki, path } = this.image;
    const label = joinLabel(this.caption, this.width);
    return isWiki ? `![[${path}${label && '|' + label}]]` : `![${label}](${path})`;
  }

  /** Swap the image's link in the note, only if it is still where we found it. */
  writeLink(text) {
    const { editor } = this.view;
    const { line, ch, raw } = this.image;
    const from = { line, ch };
    const to = { line, ch: ch + raw.length };
    if (editor.getRange(from, to) !== raw) {
      new Notice('The note changed, so the image was not updated');
      return;
    }
    editor.replaceRange(text, from, to);
    super.close();
  }

  /** Ask before losing edits when closing with Escape, the X or a click outside. */
  close() {
    const hasChanges = this.caption !== this.image.caption || (this.original && this.isEdited);
    if (hasChanges) new DiscardDialog(this.app, () => super.close()).open();
    else super.close();
  }
}

// ---------------------------------------------------------------------------
// 11. Toolbar
// ---------------------------------------------------------------------------

const GAP = null;

function showMenu(e, titles, onPick) {
  const menu = new Menu();
  titles.forEach((title, index) => menu.addItem((item) => item.setTitle(title).onClick(() => onPick(index))));
  menu.showAtMouseEvent(e);
}

const toolbarOf = (view) => view.contentEl.querySelector(':scope > .wy-bar');

/** Add the toolbar to a note, unless it already has one. */
function addToolbar(plugin, view) {
  if (toolbarOf(view)) return;
  const { app } = plugin;

  const command = (id) => () => {
    app.workspace.setActiveLeaf(view.leaf, { focus: true });
    app.commands.executeCommandById(id);
  };
  const history = (action) => () => { view.editor[action](); view.editor.focus(); };
  const pickHeading = (e) => showMenu(e,
    ['Text', 'Heading 1', 'Heading 2', 'Heading 3', 'Heading 4'],
    (level) => setHeading(view.editor, level));
  const pickLanguage = (e) => showMenu(e,
    CODE_LANGUAGES.map((language) => language || 'plain'),
    (index) => setCodeBlock(view.editor, CODE_LANGUAGES[index]));

  const buttons = [
    ['heading', 'Heading', pickHeading],
    ['bold', 'Bold', command('editor:toggle-bold')],
    ['italic', 'Italic', command('editor:toggle-italics')],
    ['strikethrough', 'Strikethrough', command('editor:toggle-strikethrough')],
    ['highlighter', 'Highlight', command('editor:toggle-highlight')],
    ['code', 'Inline code', command('editor:toggle-code')],
    GAP,
    ['list', 'Bullet list', command('editor:toggle-bullet-list')],
    ['list-ordered', 'Numbered list', command('editor:toggle-numbered-list')],
    ['check-square', 'Checklist', command('editor:toggle-checklist-status')],
    ['quote', 'Quote', command('editor:toggle-blockquote')],
    GAP,
    ['link', 'Link', () => editLink(app, view.editor)],
    ['image', 'Image', () => plugin.insertImages(view)],
    ['paperclip', 'Attach files', () => plugin.attachFiles(view)],
    ['table', 'Table', () => insertTable(app, view.editor)],
    ['square-code', 'Code block', pickLanguage],
    ['minus', 'Divider', () => insertDivider(view.editor)],
    GAP,
    ['undo-2', 'Undo', history('undo')],
    ['redo-2', 'Redo', history('redo')],
    ['moon', 'Dark theme', () => toggleTheme(app), 'wy-button wy-theme'],
    ['lock-open', 'Lock editing', () => plugin.locks.toggle(view), 'wy-button wy-lock'],
  ];

  const bar = createDiv('wy-bar');
  buttons.forEach((button) => {
    if (button === GAP) bar.createDiv('wy-gap');
    else iconButton(bar, ...button).onmousedown = (e) => e.preventDefault(); // keep the text selection
  });
  view.contentEl.addClass('wy-host');
  view.contentEl.prepend(bar);
  showTheme(view);
}

const isDark = () => document.body.hasClass('theme-dark');

function toggleTheme(app) { app.changeTheme(isDark() ? 'moonstone' : 'obsidian'); }

/** The button shows the theme you get by clicking it. */
function showTheme(view) {
  const button = toolbarOf(view)?.querySelector('.wy-theme');
  if (!button) return;
  if (isDark()) setButton(button, 'sun', 'Light theme');
  else setButton(button, 'moon', 'Dark theme');
}

function removeToolbar(view) {
  toolbarOf(view)?.remove();
  view.contentEl.removeClasses(['wy-host', 'wy-locked']);
}

// ---------------------------------------------------------------------------
// 12. Fresh start
// ---------------------------------------------------------------------------

const SESSION_KEY = 'minimal-wysiwyg-session';

/**
 * Start with no tabs and all folders collapsed after Obsidian was closed. "Reload app" keeps
 * both, because sessionStorage lasts through a reload but not through closing the window.
 * Must run before Obsidian draws its layout, so the old notes never flash up.
 */
function startFresh(app) {
  const { workspace } = app;
  const isReload = sessionStorage.getItem(SESSION_KEY);
  sessionStorage.setItem(SESSION_KEY, '1');
  if (isReload || workspace.layoutReady) return; // layoutReady: the plugin was just switched on

  app.saveLocalStorage('file-explorer-unfold', null); // which folders were open
  skipSavedTabs(workspace);

  // Safety net, in case a future Obsidian version loads its layout differently.
  workspace.onLayoutReady(() => {
    const oldTabs = [];
    workspace.iterateRootLeaves((leaf) => { if (leaf.getViewState().type !== 'empty') oldTabs.push(leaf); });
    oldTabs.forEach((leaf) => leaf.detach());
  });
}

/** Swap the saved tabs for one empty tab the first time Obsidian loads its layout. */
function skipSavedTabs(workspace) {
  const { setLayout } = workspace;
  if (typeof setLayout !== 'function') return;
  workspace.setLayout = (layout) => {
    delete workspace.setLayout; // back to Obsidian's own from now on
    const emptyTab = { type: 'leaf', state: { type: 'empty', state: {} } };
    const main = { type: 'split', direction: 'vertical', children: [{ type: 'tabs', children: [emptyTab] }] };
    const { floating, active, ...rest } = layout ?? {};
    return setLayout.call(workspace, { ...rest, main });
  };
}

// ---------------------------------------------------------------------------
// 13. Machine notes
// ---------------------------------------------------------------------------

const PRIVILEGE_CHECKS = {
  Linux: [
    'Sudo rights: `sudo -l`',
    'SUID files: `find / -perm -4000 -type f 2>/dev/null`',
    'Capabilities: `getcap -r / 2>/dev/null`',
    'Cron jobs: `cat /etc/crontab`',
    'Local services: `ss -tlnp`',
    'Passwords in config files and history',
    'Kernel version: `uname -a`',
  ],
  Windows: [
    'Privileges and groups: `whoami /all`',
    'Saved credentials: `cmdkey /list`',
    'Services: weak permissions, unquoted paths',
    'Scheduled tasks: `schtasks /query /fo LIST /v`',
    'Local services: `netstat -ano`',
    'Passwords in files, registry and PowerShell history',
    'Windows version and patches: `systeminfo`',
  ],
};

const BULLET = '- '; // the space matters: a lone dash turns the line above into a heading

/** The text of a new machine note. Change the sections here. */
function machineTemplate({ ip, os }) {
  const target = ip || '<target>';
  return `---
IP: "${ip}"
System: ${os}
Difficulty:
Status: In progress
---

## Ports

${fenced(`nmap -p- --min-rate 1000 ${target}\nnmap -sC -sV -p <ports> ${target}\nnmap -sU --top-ports 100 ${target}`, 'bash')}

| Port | Service | Version | Notes |
| --- | --- | --- | --- |
|  |  |  |  |
|  |  |  |  |
|  |  |  |  |

## Enumeration

${BULLET}

## Foothold

${BULLET}

## Privilege escalation

${PRIVILEGE_CHECKS[os].map((check) => `- [ ] ${check}`).join('\n')}

## Flags

| Flag | Value |
| --- | --- |
| local.txt |  |
| proof.txt |  |

## Lessons learned

${BULLET}
`;
}

/** Asks for the machine's details, then creates its note and opens it. */
class MachineDialog extends Dialog {
  constructor(app, attachments, folder) {
    super(app, 'New machine');
    this.attachments = attachments;
    this.folder = folder.path;
    this.name = '';
    this.ip = '';
    this.os = 'Linux';
  }

  build() {
    const systems = new Map(Object.keys(PRIVILEGE_CHECKS).map((os) => [os, os]));
    const folders = this.app.vault.getAllLoadedFiles()
      .filter((file) => file instanceof TFolder && !this.attachments.contains(file.path))
      .sort((a, b) => a.path.localeCompare(b.path, undefined, { numeric: true }))
      .map((folder) => [folder.path, folder.isRoot() ? 'No folder' : folder.path]);

    const name = this.textRow('Name', this.name, (value) => { this.name = value; });
    this.textRow('IP', this.ip, (value) => { this.ip = value; }, 'Optional');
    this.choiceRow('System', systems, this.os, (value) => { this.os = value; });
    this.choiceRow('Folder', new Map(folders), this.folder, (value) => { this.folder = value; });
    this.submitRow('Create', () => this.create());
    focusSoon(name);
  }

  async create() {
    if (this.isCreating) return;
    const { vault, workspace } = this.app;
    const name = cleanFileName(this.name);
    if (!name) {
      new Notice('Give the machine a name');
      return;
    }
    this.isCreating = true;
    try {
      const path = normalizePath(`${this.folder}/${name}.md`);
      if (await vault.adapter.exists(path)) {
        new Notice(`"${name}" already exists in this folder`);
        return;
      }
      const ip = this.ip.replace(/[^\w.:-]/g, '');
      const file = await vault.create(path, machineTemplate({ ip, os: this.os }));
      this.close();
      await workspace.getLeaf(false).openFile(file);
    } catch (error) {
      reportError('Could not create the note', error);
    } finally {
      this.isCreating = false;
    }
  }
}

// ---------------------------------------------------------------------------
// 14. Locks
// ---------------------------------------------------------------------------

/** Return to the same place in the note. A page still being drawn needs a few tries. */
function keepScroll(view, scroll, tries = 30) {
  const mode = view.currentMode;
  mode.applyScroll(scroll);
  window.requestAnimationFrame(() => {
    if (tries > 0 && view.currentMode === mode && Math.abs(mode.getScroll() - scroll) > 1) keepScroll(view, scroll, tries - 1);
  });
}

/** Remembers which notes are locked and keeps those in reading view. */
class Locks {
  constructor(plugin) {
    this.plugin = plugin;
    this.paths = new Set();
  }

  load() {
    this.paths = new Set(this.plugin.settings.locked ?? []);
  }

  save() {
    this.plugin.settings.locked = [...this.paths].sort();
    return this.plugin.saveSettings();
  }

  register() {
    const { plugin } = this;
    const { vault } = plugin.app;
    plugin.registerEvent(vault.on('rename', (file, oldPath) => this.onRename(file.path, oldPath)));
    plugin.registerEvent(vault.on('delete', (file) => { if (this.paths.delete(file.path)) this.save(); }));
    plugin.registerDomEvent(document, 'click', (e) => {
      if (!e.target.matches?.('.wy-locked input[type="checkbox"]')) return;
      e.preventDefault(); // reading view normally lets you tick checklists
      e.stopPropagation();
    }, { capture: true });
    plugin.registerDomEvent(document, 'focusin', (e) => {
      if (e.target.closest?.('.wy-locked :is(.metadata-container, .inline-title)')) e.target.blur();
    });

    // Choose the view before a note is drawn, so a locked note never shows its editor first.
    const locks = this;
    const { viewers } = plugin;
    replaceMethod(plugin, MarkdownView.prototype, 'setState', (setState) => async function (state, result) {
      const newState = locks.adjustState(this, state);
      const isSwitching = newState?.mode && newState.mode !== this.getMode();
      if (isSwitching) viewers.leavePage(this);
      const done = await setState.call(this, newState, result);
      if (isSwitching) viewers.enterPage(this);
      return done;
    });
  }

  adjustState(view, state) {
    const oldPath = view.file?.path;
    const path = state?.file ?? oldPath;
    if (this.paths.has(path)) {
      const wantsToEdit = path === oldPath && state.mode === 'source' && view.getMode() === 'preview';
      if (wantsToEdit) this.shake(view);
      return { ...state, mode: 'preview' };
    }
    // Going from a locked note to an open one in the same tab
    if (path !== oldPath && this.paths.has(oldPath)) return { ...state, mode: 'source' };
    return state;
  }

  /** Point at the lock when someone tries to edit. A message would cover the button. */
  shake(view) {
    const steps = [0, -4, 4, -3, 3, 0].map((x) => ({ transform: `translateX(${x}px)` }));
    view.contentEl.querySelector('.wy-lock')?.animate(steps, 350);
  }

  async toggle(view) {
    const { path } = view.file;
    const lock = !this.paths.has(path);
    if (lock) this.paths.add(path);
    else this.paths.delete(path);
    for (const note of this.plugin.notes.filter((other) => other.file?.path === path)) {
      const scroll = note.currentMode.getScroll();
      await note.setState({ ...note.getState(), mode: lock ? 'preview' : 'source' }, { history: false });
      keepScroll(note, scroll);
      this.show(note);
    }
    await this.save();
  }

  /** Match a note's button and view to its lock. */
  show(view) {
    const isLocked = this.paths.has(view.file?.path);
    view.contentEl.toggleClass('wy-locked', isLocked);
    const button = toolbarOf(view)?.querySelector('.wy-lock');
    if (button && button.hasClass('is-on') !== isLocked) {
      button.toggleClass('is-on', isLocked);
      if (isLocked) setButton(button, 'lock', 'Unlock editing');
      else setButton(button, 'lock-open', 'Lock editing');
    }
    if (isLocked && view.getMode() !== 'preview') view.setState(view.getState(), { history: false });
  }

  /** Locks follow notes when they, or the folders around them, are renamed or moved. */
  onRename(newPath, oldPath) {
    const moved = [...this.paths].filter((path) => isInside(path, oldPath));
    if (!moved.length) return;
    moved.forEach((path) => {
      this.paths.delete(path);
      this.paths.add(newPath + path.slice(oldPath.length));
    });
    this.save();
  }
}

// ---------------------------------------------------------------------------
// 15. Attachments
// ---------------------------------------------------------------------------

const FILE_KINDS = {
  Photos: [...IMAGE_TYPES, 'tif', 'tiff', 'heic'],
  Videos: ['mp4', 'mkv', 'webm', 'mov', 'avi', 'm4v', 'ogv', 'wmv', 'flv'],
  Audio: ['mp3', 'wav', 'm4a', 'ogg', 'flac', '3gp', 'opus'],
  Docs: ['pdf', 'doc', 'docx', 'odt', 'rtf', 'txt', 'xls', 'xlsx', 'ods', 'csv', 'ppt', 'pptx', 'odp', 'epub'],
};

const KIND_BY_EXTENSION = new Map(
  Object.entries(FILE_KINDS).flatMap(([kind, extensions]) => extensions.map((extension) => [extension, kind])),
);

const kindOf = (extension) => KIND_BY_EXTENSION.get(extension.toLowerCase()) ?? 'Other';

/**
 * Sorts attachments by the folder of their note, then by kind:
 * a screenshot in "Linux/Lame" goes to "attachments/Linux/Photos".
 */
class Attachments {
  constructor(plugin) {
    this.plugin = plugin;
    this.app = plugin.app;
    this.queue = Promise.resolve(); // folder moves run one at a time
  }

  /** The attachment folder from Obsidian's settings, or '' when it is not one fixed folder. */
  get root() {
    const path = this.app.vault.getConfig('attachmentFolderPath') ?? '';
    return path.startsWith('.') ? '' : path.replace(/^\/+|\/+$/g, '');
  }

  contains(path) {
    const { root } = this;
    return !!root && isInside(path, root);
  }

  register() {
    const { plugin, app } = this;
    const { vault } = app;

    // Obsidian asks this for every file that is pasted, dropped or recorded into a note.
    if (typeof vault.getAvailablePathForAttachments === 'function') {
      replaceMethod(plugin, vault, 'getAvailablePathForAttachments', (original) => async (name, extension, note) => {
        if (!this.root) return original.call(vault, name, extension, note);
        const folder = this.folderFor(note, extension);
        await this.makeFolder(folder);
        return this.freePath(folder, name, extension);
      });
    }

    plugin.registerEvent(vault.on('rename', (file, oldPath) => {
      if (!(file instanceof TFolder) || !this.root || this.contains(file.path) || this.contains(oldPath)) return;
      this.queue = this.queue.then(() => this.followFolder(oldPath, file.path)).catch(console.error);
    }));
    plugin.addFolderMenuItem('Sort attachments', 'folder-tree', (folder) => folder.path === this.root, () => this.sort());
    plugin.addCommand({ id: 'sort-attachments', name: 'Sort attachments', callback: () => this.sort() });
    plugin.addCommand({ id: 'toggle-attachments', name: 'Show or hide attachments', callback: () => this.toggle() });

    this.style = document.head.createEl('style');
    plugin.register(() => this.style.remove());
    plugin.addExplorerButton('wy-attachments', 'eye', 'Hide attachments', () => this.toggle(), () => this.show());
    this.show();
  }

  // --- Where files go ---

  folderFor(note, extension) {
    const parent = note?.parent;
    const inside = parent && !parent.isRoot() && !this.contains(parent.path) ? `${parent.path}/` : '';
    return `${this.root}/${inside}${kindOf(extension)}`;
  }

  /** Save any picked file for a note under its own name. Returns the link to it. */
  async addFile(file, note) {
    const { vault, fileManager, embedRegistry } = this.app;
    const name = cleanFileName(file.name) || 'file';
    const path = await fileManager.getAvailablePathForAttachment(name, note.path);
    const saved = await vault.createBinary(path, await file.arrayBuffer());
    const hasCard = embedRegistry?.isExtensionRegistered(saved.extension);
    const link = fileManager.generateMarkdownLink(saved, note.path, '', hasCard ? '' : saved.name).replace(/^!/, '');
    return hasCard ? `!${link}` : link;
  }

  /** A name no other file has, because short links like ![[report.pdf]] find files by name only. */
  freePath(folder, name, extension) {
    const taken = new Set(this.app.vault.getFiles().map((file) => file.name.toLowerCase()));
    const ending = extension ? `.${extension}` : '';
    let free = name;
    for (let n = 1; taken.has((free + ending).toLowerCase()); n++) free = `${name} ${n}`;
    return `${folder}/${free}${ending}`;
  }

  async makeFolder(path) {
    if (!this.app.vault.getAbstractFileByPath(path)) await this.app.vault.createFolder(path);
  }

  /** When a folder of notes is renamed or moved, its attachments go along. */
  async followFolder(oldPath, newPath) {
    const { vault } = this.app;
    const folder = vault.getAbstractFileByPath(`${this.root}/${oldPath}`);
    const target = `${this.root}/${newPath}`;
    if (!folder || vault.getAbstractFileByPath(target)) return;
    await this.makeFolder(target.slice(0, target.lastIndexOf('/')));
    await this.move(folder, target);
  }

  /** Move a file or folder, update the links to it and clear up behind it. */
  async move(item, target) {
    const oldParent = item.parent;
    await this.app.fileManager.renameFile(item, target);
    // Obsidian puts a move off while it is still finishing another one.
    for (let tries = 0; item.path !== target && tries < 40; tries++) await sleep(50);
    if (item.path === target) await this.removeEmpty(oldParent);
  }

  /** Remove attachment folders that a move left empty. rmdir refuses when anything is still inside. */
  async removeEmpty(folder) {
    while (folder && folder.path !== this.root && this.contains(folder.path) && !folder.children.length) {
      const { parent } = folder;
      try { await rmdir(this.app.vault.adapter.getFullPath(folder.path)); } catch { return; }
      folder = parent;
    }
  }

  /** Move every attachment to the folder it belongs in. Obsidian updates the links. */
  async sort() {
    if (!this.root) {
      new Notice('Choose one attachment folder in the settings first');
      return;
    }
    const { vault } = this.app;
    const users = this.notesByAttachment();
    let count = 0;
    for (const file of vault.getFiles().filter((other) => this.contains(other.path))) {
      const folders = (users.get(file.path) ?? []).map((note) => this.folderFor(note, file.extension));
      if (!folders.length) folders.push(this.folderForUnused(file));
      if (folders.includes(file.parent.path)) continue;
      const target = `${folders[0]}/${file.name}`;
      if (vault.getAbstractFileByPath(target)) continue; // never replace a file
      await this.makeFolder(folders[0]);
      await this.move(file, target);
      count++;
    }
    new Notice(count ? `Sorted ${plural(count, 'file')}` : 'Attachments are already sorted');
  }

  /** Which notes use each attachment. */
  notesByAttachment() {
    const users = new Map();
    for (const [notePath, links] of Object.entries(this.app.metadataCache.resolvedLinks)) {
      const note = this.app.vault.getFileByPath(notePath);
      if (!note || this.contains(notePath)) continue;
      for (const path of Object.keys(links)) {
        if (!users.has(path)) users.set(path, []);
        users.get(path).push(note);
      }
    }
    return users;
  }

  /** No note uses this file. An edited picture stays with its original, others only get sorted by kind. */
  folderForUnused(file) {
    const kind = kindOf(file.extension);
    const { path } = file.parent;
    return path.split('/').pop() === kind ? path : `${path}/${kind}`;
  }

  // --- Hiding the folder ---

  toggle() {
    const { settings } = this.plugin;
    settings.hideAttachments = !settings.hideAttachments;
    this.show();
    return this.plugin.saveSettings();
  }

  show() {
    const isHidden = !!this.plugin.settings.hideAttachments && !!this.root;
    this.style.textContent = isHidden
      ? `.nav-files-container .nav-folder:has(> .nav-folder-title[data-path=${JSON.stringify(this.root)}]) { display: none; }`
      : '';
    document.querySelectorAll('.wy-attachments').forEach((button) => {
      if (isHidden) setButton(button, 'eye-off', 'Show attachments');
      else setButton(button, 'eye', 'Hide attachments');
    });
  }
}

// ---------------------------------------------------------------------------
// 16. Link previews
// ---------------------------------------------------------------------------

/** A line holding nothing but one web link: a bare address, <address> or [text](address). */
const LONE_LINK = /^\s*(?:(?:[-*+]|\d+[.)])\s+)?(?:<(https?:\/\/[^\s>]+)>|\[(?:[^[\]\\]|\\.)*\]\((https?:\/\/(?:[^\s()]|\([^\s()]*\))+)\)|(https?:\/\/\S+))\s*$/i;

/** Names that only exist in labs and home networks. */
const PRIVATE_NAMES = ['local', 'localhost', 'lan', 'home', 'internal', 'intranet', 'corp', 'arpa', 'test', 'example',
  'invalid', 'onion', 'htb', 'thm', 'vl', 'offsec', 'pg'];

const THUMBNAIL_WIDTH = 240;
const MAX_PREVIEWS = 500;
const TYPING_PAUSE = 1000; // do not look up an address that is still being typed

/** The address to look up, or null. Machines in a lab must never be contacted just by opening a note. */
function publicUrl(address) {
  let url;
  try { url = new URL(address); } catch { return null; }
  const { protocol, hostname, port, username } = url;
  const isIp = /^[\d.]+$/.test(hostname) || hostname.startsWith('[');
  const ending = hostname.split('.').pop();
  if (!/^https?:$/.test(protocol) || port || username || isIp) return null;
  if (!hostname.includes('.') || ending.length < 2 || PRIVATE_NAMES.includes(ending)) return null;
  return url.href;
}

/** The lone links in a note, skipping its properties and code blocks. Runs on every key press. */
function findLoneLinks(doc) {
  const links = [];
  let fence = null;
  let inProperties = false;
  let start = 0;
  for (const text of doc.iterLines()) {
    const isFirstLine = start === 0;
    const to = start + text.length;
    start = to + 1;
    if (text === '---' && (isFirstLine || inProperties)) {
      inProperties = isFirstLine;
      continue;
    }
    if (inProperties) continue;
    const mark = FENCE.exec(text)?.[2];
    if (fence) {
      if (mark?.startsWith(fence)) fence = null;
      continue;
    }
    if (mark) {
      fence = mark;
      continue;
    }
    const match = text.includes('://') && LONE_LINK.exec(text);
    const url = match && publicUrl(match[1] ?? match[2] ?? match[3]);
    if (url) links.push({ url, to });
  }
  return links;
}

/** True when a link in reading view has its line to itself. */
function isAlone(link) {
  const isBreak = (node) => !node || ['BR', 'UL', 'OL'].includes(node.nodeName)
    || node.matches?.('.list-bullet, .list-collapse-indicator');
  const skipSpaces = (node, step) => {
    while (node?.nodeType === Node.TEXT_NODE && !node.data.trim()) node = node[step];
    return node;
  };
  return ['P', 'LI'].includes(link.parentElement?.nodeName)
    && isBreak(skipSpaces(link.previousSibling, 'previousSibling'))
    && isBreak(skipSpaces(link.nextSibling, 'nextSibling'));
}

/** Shows a card with the title, description and picture of a web page below its link. */
class LinkPreviews {
  constructor(plugin) {
    this.plugin = plugin;
    this.adapter = plugin.app.vault.adapter;
    this.path = `${plugin.manifest.dir}/link-previews.json`;
    this.known = new Map(); // address -> preview, saved, so each page is only asked once
    this.lookups = new Map(); // address -> promise, for this session
  }

  async load() {
    try {
      if (await this.adapter.exists(this.path)) this.known = new Map(JSON.parse(await this.adapter.read(this.path)));
    } catch (error) {
      console.error(error); // a damaged file only means looking the links up again
    }
  }

  register() {
    const { plugin } = this;
    this.save = debounce(() => {
      const newest = [...this.known].slice(-MAX_PREVIEWS);
      this.adapter.write(this.path, JSON.stringify(newest)).catch(console.error);
    }, 1000, true);
    plugin.registerEditorExtension(this.editorCards());
    plugin.registerMarkdownPostProcessor((el) => {
      el.querySelectorAll('a.external-link').forEach((link) => {
        const url = isAlone(link) && publicUrl(link.href);
        if (url) link.after(this.card(url));
      });
    });
  }

  /** Cards in the editor. They are drawn below the line and are not part of the note's text. */
  editorCards() {
    const previews = this;

    class CardWidget extends WidgetType {
      constructor(url) {
        super();
        this.url = url;
      }

      eq(other) { return other.url === this.url; }

      toDOM(view) {
        if (view.dom.closest('.cm-table-widget')) return createDiv();
        return previews.card(this.url, () => view.requestMeasure());
      }

      ignoreEvent() { return true; }
    }

    const draw = (state) => {
      if (!state.field(editorLivePreviewField, false)) return Decoration.none;
      return Decoration.set(findLoneLinks(state.doc).map(({ url, to }) =>
        Decoration.widget({ widget: new CardWidget(url), side: 1, block: true }).range(to)));
    };
    return StateField.define({
      create: draw,
      update(cards, { state, startState, docChanged }) {
        const isLive = (other) => other.field(editorLivePreviewField, false);
        return docChanged || isLive(state) !== isLive(startState) ? draw(state) : cards;
      },
      provide: (field) => EditorView.decorations.from(field),
    });
  }

  card(url, onResize) {
    const el = createDiv('wy-card-holder');
    const known = this.known.get(url);
    if (known) {
      this.fill(el, url, known);
      return el;
    }
    window.setTimeout(async () => {
      if (!el.isConnected) return;
      const preview = await this.lookUp(url);
      if (!preview || !el.isConnected) return;
      this.fill(el, url, preview);
      onResize?.();
    }, TYPING_PAUSE);
    return el;
  }

  fill(el, url, { title, description, site, image }) {
    const card = createCard(el, { label: url, title, description, detail: site, onClick: () => window.open(url) });
    if (image) card.prepend(createEl('img', { attr: { src: image, alt: '', draggable: 'false' } }));
  }

  // --- Looking pages up ---

  lookUp(url) {
    if (!this.lookups.has(url)) {
      this.lookups.set(url, this.fetchPreview(url).then((preview) => {
        if (preview) {
          this.known.set(url, preview);
          this.save();
        }
        return preview;
      }).catch(() => null)); // offline, blocked or gone: just show the link
    }
    return this.lookups.get(url);
  }

  async fetchPreview(url) {
    const isPage = (response) => /html/i.test(response.headers['content-type'] ?? '');
    // Ask what it is first, so a link to a big download does not download it.
    const head = await this.request(url, 'HEAD');
    if (head.status < 400 && !isPage(head)) return null;
    const page = await this.request(url, 'GET');
    if (page.status >= 400 || !isPage(page)) return null;

    const preview = this.readPage(url, page);
    if (!preview.title) return null;
    preview.image = preview.image ? await this.thumbnail(preview.image).catch(() => '') : '';
    return preview;
  }

  async request(url, method) {
    const tooLong = sleep(15000).then(() => { throw new Error('timeout'); });
    return Promise.race([requestUrl({ url, method, throw: false }), tooLong]);
  }

  readPage(url, { arrayBuffer, headers }) {
    const start = new TextDecoder('latin1').decode(arrayBuffer.slice(0, 2048));
    const charset = /charset=["']?([\w-]+)/i.exec((headers['content-type'] ?? '') + start)?.[1] ?? 'utf-8';
    let decoder;
    try { decoder = new TextDecoder(charset); } catch { decoder = new TextDecoder(); }
    const doc = new DOMParser().parseFromString(decoder.decode(arrayBuffer), 'text/html');

    const read = (...names) => {
      for (const name of names) {
        const text = doc.querySelector(`meta[property="${name}"], meta[name="${name}"]`)?.getAttribute('content');
        if (text?.trim()) return text.replace(/\s+/g, ' ').trim();
      }
      return '';
    };
    const picture = read('og:image:secure_url', 'og:image', 'twitter:image', 'twitter:image:src');
    let image = '';
    try { image = picture && publicUrl(new URL(picture, url).href); } catch { /* not an address */ }
    const title = read('og:title', 'twitter:title') || (doc.title ?? '').replace(/\s+/g, ' ').trim();
    return {
      title: title.slice(0, 200),
      description: read('og:description', 'twitter:description', 'description').slice(0, 300),
      site: new URL(url).hostname.replace(/^www\./, ''),
      image,
    };
  }

  /** A small copy of the picture, kept with the preview so it also works offline. */
  async thumbnail(url) {
    const { status, arrayBuffer } = await this.request(url, 'GET');
    if (status >= 400) return '';
    const picture = await createImageBitmap(new Blob([arrayBuffer]));
    if (Math.min(picture.width, picture.height) < 32) return ''; // tracking pixels and tiny icons
    const scale = Math.min(1, THUMBNAIL_WIDTH / picture.width);
    return copyToCanvas(picture, picture.width * scale, picture.height * scale).toDataURL('image/webp', 0.8);
  }
}

// ---------------------------------------------------------------------------
// 17. File cards
// ---------------------------------------------------------------------------

/** Files Obsidian cannot show itself, with their icons. */
const CARD_FILES = {
  'file-text': ['doc', 'docx', 'odt', 'rtf', 'txt', 'epub', 'log'],
  'file-spreadsheet': ['xls', 'xlsx', 'ods', 'csv'],
  presentation: ['ppt', 'pptx', 'odp'],
  'file-archive': ['zip', '7z', 'rar', 'tar', 'gz', 'tgz', 'iso'],
  'file-code': ['py', 'sh', 'ps1', 'bat', 'cmd', 'c', 'h', 'cpp', 'cs', 'php', 'js', 'html', 'json', 'xml', 'yaml', 'yml', 'conf'],
  'file-video': ['avi', 'm4v', 'wmv', 'flv'],
  'file-image': ['tif', 'tiff', 'heic'],
  file: ['exe', 'msi', 'dll', 'pcap', 'pcapng', 'cap', 'kdbx', 'ovpn', 'rdp', 'key', 'pem', 'db', 'sqlite'],
};

function fileSize(bytes) {
  const units = ['B', 'KB', 'MB', 'GB'];
  let unit = 0;
  while (bytes >= 1000 && unit < units.length - 1) {
    bytes /= 1024;
    unit++;
  }
  return `${bytes < 10 && unit ? bytes.toFixed(1) : Math.round(bytes)} ${units[unit]}`;
}

/** An attached file as a card with its name, type and size. */
class FileCard extends Component {
  constructor(app, el, file, icon) {
    super();
    Object.assign(this, { app, el, file, icon });
  }

  loadFile() {
    const { app, el, file, icon } = this;
    el.empty();
    el.addClass('wy-file');
    const card = createCard(el, {
      label: 'Show in folder',
      title: file.name,
      detail: `${file.extension.toUpperCase()} · ${fileSize(file.stat.size)}`,
      onClick: (e) => {
        e.preventDefault();
        e.stopPropagation();
        app.showInFolder(file.path);
      },
    });
    const iconBox = createDiv('wy-card-icon');
    setIcon(iconBox, icon);
    card.prepend(iconBox);
  }
}

function registerFileCards(plugin) {
  const { app } = plugin;
  const registry = app.embedRegistry;
  if (!registry?.registerExtension) return; // Obsidian then shows its own plain box
  for (const [icon, extensions] of Object.entries(CARD_FILES)) {
    for (const extension of extensions.filter((name) => !registry.isExtensionRegistered(name))) {
      registry.registerExtension(extension, ({ containerEl }, file) => new FileCard(app, containerEl, file, icon));
      plugin.register(() => registry.unregisterExtension(extension));
    }
  }
}

// ---------------------------------------------------------------------------
// 18. Safe opening
// ---------------------------------------------------------------------------

/** Next to documents and media, these only ever open in a viewer, browser or text editor. */
const SAFE_FILES = ['md', 'canvas', 'base', 'html', 'htm', 'log', 'json', 'xml', 'yaml', 'yml'];

const isSafeToOpen = (extension) =>
  kindOf(extension) !== 'Other' || SAFE_FILES.includes(extension.toLowerCase());

function isFolder(path) {
  try { return statSync(path).isDirectory(); } catch { return false; }
}

/**
 * Obsidian hands every file it cannot show to Windows, after asking about it. This steps in first:
 * clicking such a file shows it in its folder. "Open in default app" still opens the known kinds.
 */
class SafeOpening {
  constructor(plugin) { this.plugin = plugin; }

  register() {
    const ipc = window.electron?.ipcRenderer;
    if (!ipc) return;
    replaceMethod(this.plugin, ipc, 'send', (send) => (channel, ...args) => {
      const isClick = channel === 'open-url';
      const isOpening = isClick || channel === 'open-with-default-app';
      if (isOpening && /^file:/i.test(args[0]) && !this.allows(args[0], isClick)) return undefined;
      return send.call(ipc, channel, ...args);
    });
  }

  /** True when a file may be opened. Shows it in its folder when not. */
  allows(url, isClick) {
    let path;
    try { path = fileURLToPath(url); } catch { return false; }
    if (!isClick && isSafeToOpen(extname(path).slice(1))) return true;
    if (isFolder(path)) return true;
    this.reveal(path);
    if (!isClick) new Notice('Shown in its folder. Programs are not started from here.');
    return false;
  }

  reveal(path) { window.electron.remote.shell.showItemInFolder(path); }
}

// ---------------------------------------------------------------------------
// 19. Viewers
// ---------------------------------------------------------------------------

const PLAYER_FILES = ['mp3', 'wav', 'm4a', '3gp', 'flac', 'ogg', 'oga', 'opus', 'mp4', 'webm', 'ogv', 'mov', 'mkv'];
const SPEEDS = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];
const MAX_PLACES = 200;
const HANDOVER_TIME = 5000; // how long a page may take to draw its copy of a video

function clockTime(seconds) {
  if (!Number.isFinite(seconds)) return '--:--';
  const total = Math.floor(seconds);
  const pad = (n) => String(n).padStart(2, '0');
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor(total / 60) % 60;
  return hours ? `${hours}:${pad(minutes)}:${pad(total % 60)}` : `${minutes}:${pad(total % 60)}`;
}

const videoFrame = (video) => copyToCanvas(video, video.videoWidth, video.videoHeight);

function toggleFullscreen(el) {
  if (document.fullscreenElement) document.exitFullscreen();
  else el.requestFullscreen().catch(console.error);
}

/** Remembers on this computer where you stopped in each file, plus the volume and speed. */
class ViewerMemory {
  constructor(app) {
    this.app = app;
    this.data = { places: {}, volume: 1, speed: 1, ...app.loadLocalStorage('minimal-wysiwyg-viewers') };
    this.save = debounce(() => app.saveLocalStorage('minimal-wysiwyg-viewers', this.data), 500);
  }

  set(changes) {
    Object.assign(this.data, changes);
    this.save();
  }

  place(file) { return this.data.places[file.path]; }

  setPlace(file, place) {
    const { [file.path]: _, ...others } = this.data.places;
    const places = Object.entries(others).slice(1 - MAX_PLACES);
    if (place) places.push([file.path, place]);
    this.set({ places: Object.fromEntries(places) });
  }
}

/** One control bar for a video or audio element, in place of the browser's own. */
class Player {
  constructor(viewers, holder, media, file) {
    Object.assign(this, { viewers, holder, media, file, memory: viewers.memory });
    this.isVideo = media.nodeName === 'VIDEO';
    this.buildBar();
    this.bindMedia();
    this.bindKeys();
    this.start();
  }

  get isPlaying() { return !this.media.paused && !this.media.ended; }

  buildBar() {
    const { holder, media, isVideo } = this;
    media.controls = false;
    holder.addClasses(['wy-player', isVideo ? 'is-video' : 'is-audio']);
    holder.tabIndex = -1;
    const bar = holder.createDiv('wy-player-bar');
    if (!isVideo) bar.createDiv({ cls: 'wy-player-name', text: this.file.basename });
    const row = bar.createDiv('wy-player-row');
    const button = (icon, label, run, cssClass = '') =>
      iconButton(row, icon, label, run, `wy-player-button ${cssClass}`);

    this.playButton = button('play', 'Play', () => this.togglePlay(), 'wy-play');
    button('rotate-ccw', 'Back 10 seconds', () => this.skip(-10), 'wy-extra');
    button('rotate-cw', 'Forward 10 seconds', () => this.skip(10), 'wy-extra');
    this.time = row.createSpan('wy-player-time');
    this.seek = this.slider(row, 'wy-seek', 'Position', () => { media.currentTime = Number(this.seek.value); });
    this.muteButton = button('volume-2', 'Mute', () => { media.muted = !media.muted; });
    this.volume = this.slider(row, 'wy-volume wy-extra', 'Volume', () => {
      media.muted = false;
      media.volume = Number(this.volume.value);
    });
    this.volume.max = 1;
    this.volume.step = 0.05;

    this.speed = row.createEl('select', { cls: 'wy-speed', attr: { 'aria-label': 'Speed' } });
    SPEEDS.forEach((speed) => this.speed.createEl('option', { value: String(speed), text: `${speed}×` }));
    this.speed.onchange = () => { media.playbackRate = Number(this.speed.value); };

    if (isVideo) {
      if (holder.hasClass('internal-embed')) {
        button('camera', 'Save this frame in the note', () => this.saveFrame(), 'wy-extra');
      }
      if (document.pictureInPictureEnabled) {
        button('picture-in-picture-2', 'Small floating window', () => this.togglePopOut(), 'wy-extra');
      }
      button('maximize', 'Full screen', () => toggleFullscreen(holder));
      media.onclick = () => this.togglePlay();
      media.ondblclick = () => toggleFullscreen(holder);
    }
    // Clicks are for the player. Otherwise the note selects it and takes the keyboard.
    ['mousedown', 'click', 'dblclick'].forEach((type) => {
      [bar, media].forEach((el) => el.addEventListener(type, (e) => e.stopPropagation()));
    });
  }

  slider(parent, cssClass, label, onInput) {
    const input = parent.createEl('input', { type: 'range', cls: `wy-slider ${cssClass}`, attr: { 'aria-label': label } });
    input.min = 0;
    input.step = 0.1;
    input.value = 0;
    input.oninput = () => {
      onInput();
      this.fill(input);
    };
    return input;
  }

  /** Colour the part of a slider that is behind its handle. */
  fill(input) { input.style.setProperty('--fill', `${(input.value / (input.max || 1)) * 100}%`); }

  bindMedia() {
    const { media, memory } = this;
    const on = (types, run) => types.split(' ').forEach((type) => media.addEventListener(type, run));
    on('timeupdate durationchange seeked', () => this.showTime());
    on('play pause ended', () => this.showPlaying());
    on('play', () => this.viewers.pauseOthers(media));
    on('timeupdate pause', () => this.remember());
    on('volumechange', () => {
      this.showVolume();
      if (this.isReady && media.volume !== this.lastVolume) memory.set({ volume: media.volume }); // not when muting
      this.lastVolume = media.volume;
    });
    on('ratechange', () => {
      this.speed.value = String(media.playbackRate);
      if (this.isReady) memory.set({ speed: media.playbackRate });
    });
    on('error', () => this.showError());
  }

  start() {
    const { media, memory, file } = this;
    media.volume = this.lastVolume = memory.data.volume;
    media.playbackRate = memory.data.speed;
    this.speed.value = String(memory.data.speed);
    this.showVolume();
    this.showTime();
    this.showPlaying();
    if (media.error) this.showError();
    this.showHandedFrame();

    const begin = () => {
      this.isReady = true;
      if (this.takeOver()) return;
      const place = memory.place(file);
      const startsElsewhere = media.src.includes('#t='); // ![[video.mp4#t=60]]
      if (place && !startsElsewhere && place < media.duration) media.currentTime = place;
    };
    const measure = () => {
      if (media.duration !== Infinity) {
        begin();
        return;
      }
      // Screen recordings often do not say how long they are. Jumping to the end finds out.
      const found = () => {
        if (media.duration === Infinity) return;
        media.removeEventListener('durationchange', found);
        media.currentTime = 0;
        begin();
      };
      media.addEventListener('durationchange', found);
      media.currentTime = Number.MAX_SAFE_INTEGER;
    };
    if (media.readyState >= HTMLMediaElement.HAVE_METADATA) measure();
    else media.addEventListener('loadedmetadata', measure, { once: true });
  }

  // --- Going on from another copy of the same file ---

  snapshot() {
    const { media, isVideo } = this;
    const state = {
      at: performance.now(),
      time: media.currentTime,
      isPlaying: this.isPlaying,
      volume: media.volume,
      muted: media.muted,
      speed: media.playbackRate,
    };
    if (isVideo && media.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA) {
      state.frame = videoFrame(media).toDataURL('image/jpeg', 0.9);
      state.shape = `${media.videoWidth} / ${media.videoHeight}`;
    }
    return state;
  }

  /** Show the last picture while the video loads, so it does not go black or change size. */
  showHandedFrame() {
    const state = this.viewers.handover(this.file);
    if (!state?.frame) return;
    this.media.poster = state.frame;
    this.media.style.aspectRatio = state.shape;
  }

  takeOver() {
    const state = this.viewers.handover(this.file);
    if (!state || !this.isReady) return false;
    const { media } = this;
    const passed = state.isPlaying ? ((performance.now() - state.at) / 1000) * state.speed : 0;
    Object.assign(media, { volume: state.volume, muted: state.muted, playbackRate: state.speed });
    media.currentTime = Math.min(state.time + passed, media.duration || Infinity);
    if (state.isPlaying) media.play().catch(console.error);
    return true;
  }

  // --- Showing the state ---

  showTime() {
    const { media, seek } = this;
    const { duration, currentTime } = media;
    seek.max = Number.isFinite(duration) ? duration : 0;
    seek.value = currentTime;
    this.fill(seek);
    this.time.setText(`${clockTime(Math.min(currentTime, duration || 0))} / ${clockTime(duration)}`);
  }

  showPlaying() {
    const { isPlaying, playButton } = this;
    if (isPlaying) setButton(playButton, 'pause', 'Pause');
    else setButton(playButton, 'play', 'Play');
    this.holder.toggleClass('is-playing', isPlaying);
  }

  showVolume() {
    const volume = this.media.muted ? 0 : this.media.volume;
    this.volume.value = volume;
    this.fill(this.volume);
    if (volume === 0) setButton(this.muteButton, 'volume-x', 'Unmute');
    else setButton(this.muteButton, volume < 0.5 ? 'volume-1' : 'volume-2', 'Mute');
  }

  showError() {
    if (this.holder.querySelector('.wy-player-error')) return;
    this.holder.addClass('has-error');
    const box = this.holder.createDiv('wy-player-error');
    box.createSpan({ text: `${this.file.name} cannot be played here.` });
    box.createEl('button', { text: 'Open in another app' }).onclick = () =>
      this.viewers.app.openWithDefaultApp(this.file.path, true);
  }

  remember() {
    const { currentTime, duration } = this.media;
    if (!this.isReady || !Number.isFinite(duration)) return;
    const isWorthIt = currentTime > 3 && currentTime < duration - 3;
    const place = isWorthIt ? Math.floor(currentTime) : undefined;
    if (place !== this.memory.place(this.file)) this.memory.setPlace(this.file, place);
  }

  // --- Actions ---

  togglePlay() {
    if (this.media.paused) this.media.play().catch(console.error);
    else this.media.pause();
  }

  skip(seconds) {
    const { media } = this;
    media.currentTime = clamp(media.currentTime + seconds, 0, media.duration || 0);
  }

  togglePopOut() {
    if (document.pictureInPictureElement) document.exitPictureInPicture();
    else this.media.requestPictureInPicture().catch(console.error);
  }

  /** Save what the video shows now as a picture, just below the video. */
  async saveFrame() {
    const { media, file, holder, viewers } = this;
    const view = viewers.plugin.noteAround(holder);
    if (!view || view.getMode() !== 'source') {
      new Notice('Unlock the note first, so the picture can be added');
      return;
    }
    if (media.readyState < HTMLMediaElement.HAVE_CURRENT_DATA) return;
    try {
      const caption = `${cleanCaption(file.basename)} at ${clockTime(media.currentTime)}`;
      const blob = await canvasToBlob(videoFrame(media), 'image/png');
      const { images } = viewers.plugin;
      const image = await images.save('png', await blob.arrayBuffer(), view.file);
      this.insertBelow(view.editor, images.link(image, view.file, caption));
      new Notice('Frame saved below the video');
    } catch (error) {
      reportError('Could not save this frame', error);
    }
  }

  /** Below the video and the frames that were saved from it before. */
  insertBelow(editor, text) {
    let { line } = editor.offsetToPos(editor.cm.posAtDOM(this.holder));
    const earlierFrame = `|${cleanCaption(this.file.basename)} at `;
    for (let next = line + 1; next < editor.lineCount(); next++) {
      const content = editor.getLine(next);
      if (content.includes(earlierFrame)) line = next;
      else if (content.trim()) break;
    }
    editor.replaceRange(`\n\n${text}`, { line, ch: editor.getLine(line).length });
  }

  bindKeys() {
    const { holder, media, isVideo } = this;
    const changeVolume = (step) => { media.volume = clamp(media.volume + step, 0, 1); };
    const keys = {
      ' ': () => this.togglePlay(),
      k: () => this.togglePlay(),
      arrowleft: () => this.skip(-5),
      arrowright: () => this.skip(5),
      arrowup: () => changeVolume(0.1),
      arrowdown: () => changeVolume(-0.1),
      m: () => { media.muted = !media.muted; },
      ...(isVideo && { f: () => toggleFullscreen(holder) }),
    };
    holder.addEventListener('keydown', (e) => {
      const run = keys[e.key.toLowerCase()];
      const isForControl = e.target.nodeName === 'SELECT' || (e.key === ' ' && e.target.nodeName === 'BUTTON');
      if (!run || isForControl || e.ctrlKey || e.altKey || e.metaKey) return;
      e.preventDefault();
      e.stopPropagation();
      run();
    });
    // Shortcuts work after a click anywhere on the player.
    holder.addEventListener('click', (e) => {
      const isMouse = e.detail > 0;
      if (isMouse && e.target.nodeName !== 'SELECT') window.setTimeout(() => holder.focus({ preventScroll: true }), 0);
    }, { capture: true });

    // In full screen the bar hides while you watch.
    let timer;
    holder.addEventListener('mousemove', () => {
      holder.removeClass('is-idle');
      window.clearTimeout(timer);
      timer = window.setTimeout(() => holder.addClass('is-idle'), 2500);
    });
  }
}

/** Better controls for videos, audio and PDFs, both inside notes and in their own tab. */
class Viewers {
  constructor(plugin) {
    this.plugin = plugin;
    this.app = plugin.app;
    this.memory = new ViewerMemory(plugin.app);
    this.done = new WeakSet(); // media elements and PDFs that already have their controls
    this.players = new WeakMap(); // the player of each media element
    this.handovers = new Map(); // file path -> what was playing when its note was locked or unlocked
  }

  register() {
    const { plugin, app } = this;
    this.wrapEmbeds(PLAYER_FILES, ({ containerEl }, file) => this.addPlayer(containerEl, file));
    this.wrapEmbeds(['pdf'], ({ containerEl }, file, subpath, embed) => {
      embed.viewer?.then?.((pdf) => this.improvePdf(containerEl, pdf, file, /page=/.test(subpath ?? '')));
    });

    plugin.onLayout(() => app.workspace.iterateAllLeaves(({ view }) => {
      const type = view.getViewType();
      if (!view.file) return;
      if (type === 'video' || type === 'audio') {
        const holder = view.contentEl.querySelector('.video-container, .audio-container');
        if (holder) this.addPlayer(holder, view.file);
      } else if (type === 'pdf') {
        view.viewer?.then?.((pdf) => this.improvePdf(view.contentEl, pdf, view.file, false));
      }
    }), 'file-open');
    plugin.register(() => this.restore());
  }

  /** Let Obsidian draw a file as usual, then improve the result. */
  wrapEmbeds(extensions, improve) {
    const creators = this.app.embedRegistry?.embedByExtension;
    if (!creators) return;
    extensions.filter((extension) => creators[extension]).forEach((extension) => {
      replaceMethod(this.plugin, creators, extension, (original) => (context, file, subpath) => {
        const embed = original(context, file, subpath);
        const { loadFile } = embed;
        embed.loadFile = async (...args) => {
          const result = await loadFile.apply(embed, args);
          try { improve(context, file, subpath, embed); } catch (error) { console.error(error); }
          return result;
        };
        return embed;
      });
    });
  }

  addPlayer(holder, file) {
    const media = holder.querySelector('video, audio');
    if (!media || this.done.has(media)) return;
    this.done.add(media);
    holder.querySelectorAll('.wy-player-bar, .wy-player-error').forEach((el) => el.remove());
    holder.removeClasses(['is-video', 'is-audio', 'has-error']);
    this.players.set(media, new Player(this, holder, media, file));
  }

  // --- Locking and unlocking ---
  // Editing and reading view are two pages, each with its own copy of a video. When a note
  // switches between them, the new copy goes on exactly where the old one was.

  playersIn(view) {
    const page = view.getMode() === 'preview' ? '.markdown-reading-view' : '.markdown-source-view';
    const media = view.contentEl.querySelectorAll(`${page} .wy-player :is(video, audio)`);
    return [...media].map((el) => this.players.get(el)).filter(Boolean);
  }

  leavePage(view) {
    this.handovers.clear();
    for (const player of this.playersIn(view)) {
      const { media, file } = player;
      if (media === document.pictureInPictureElement) continue; // the floating window just stays
      if (!player.isReady || (this.handovers.get(file.path)?.isPlaying)) continue;
      this.handovers.set(file.path, player.snapshot());
      media.pause();
    }
  }

  enterPage(view) {
    this.playersIn(view).forEach((player) => player.takeOver());
  }

  handover(file) {
    const state = this.handovers.get(file.path);
    return state && performance.now() - state.at < HANDOVER_TIME ? state : null;
  }

  pauseOthers(media) {
    document.querySelectorAll('.wy-player :is(video, audio)').forEach((other) => {
      if (other !== media) other.pause();
    });
  }

  improvePdf(holder, pdf, file, hasOwnPage) {
    const bar = holder.querySelector('.pdf-toolbar-right');
    const pages = pdf.pdfViewer?.pdfViewer;
    if (!bar || !pages || this.done.has(pdf)) return;
    this.done.add(pdf);
    holder.addClass('wy-pdf');

    const buttons = createDiv('wy-pdf-buttons');
    const button = (icon, label, run) => iconButton(buttons, icon, label, run, 'wy-pdf-button');
    if (pdf.findBar?.showSearch) button('search', 'Find in this PDF', () => pdf.findBar.showSearch());
    button('external-link', 'Open in your PDF app', () => this.app.openWithDefaultApp(file.path, true));
    button('maximize', 'Full screen', () => toggleFullscreen(holder));
    bar.prepend(buttons);

    // Go on reading at the same page.
    let isReady = false;
    pdf.pdfViewer.eventBus?.on('pagechanging', ({ pageNumber }) => {
      if (isReady) this.memory.setPlace(file, pageNumber > 1 ? pageNumber : undefined);
    });
    const begin = () => {
      const page = this.memory.place(file);
      if (page && page <= pages.pagesCount && !hasOwnPage && pages.currentPageNumber === 1) {
        pages.currentPageNumber = page;
      }
      isReady = true;
    };
    const wait = (tries) => {
      if (pages.pagesCount && pages.pageViewsReady) begin();
      else if (tries) window.setTimeout(() => wait(tries - 1), 100);
    };
    wait(100);
  }

  /** Give everything back its own controls when the plugin is switched off. */
  restore() {
    document.querySelectorAll('.wy-player-bar, .wy-player-error, .wy-pdf-buttons').forEach((el) => el.remove());
    document.querySelectorAll('.wy-player').forEach((holder) => {
      holder.removeClasses(['wy-player', 'is-video', 'is-audio', 'has-error', 'is-playing', 'is-idle']);
      const media = holder.querySelector('video, audio');
      if (media) media.controls = true;
    });
    document.querySelectorAll('.wy-pdf').forEach((holder) => holder.removeClass('wy-pdf'));
  }
}

// ---------------------------------------------------------------------------
// 20. Plugin
// ---------------------------------------------------------------------------

const BIG_FILE = 20e6; // bytes; adding one takes long enough to show a message

module.exports = class MinimalWysiwyg extends Plugin {
  async onload() {
    startFresh(this.app); // keep this first

    this.images = new ImageStore(this.app);
    new Clipboard(this.app, this.images).register(this);
    this.addCommands();
    this.addMachineButtons();

    this.previews = new LinkPreviews(this);
    const [settings] = await Promise.all([this.loadData(), this.previews.load()]);
    this.settings = settings ?? {};
    this.attachments = new Attachments(this);
    this.attachments.register();
    this.previews.register();
    registerFileCards(this);
    this.safeOpening = new SafeOpening(this);
    this.safeOpening.register();
    this.viewers = new Viewers(this);
    this.viewers.register();
    this.locks = new Locks(this);
    this.locks.load();
    this.locks.register();

    this.onLayout(() => this.notes.forEach((view) => {
      addToolbar(this, view);
      this.locks.show(view);
    }), 'active-leaf-change', 'file-open');
    this.registerEvent(this.app.workspace.on('css-change', () => this.notes.forEach(showTheme)));
    this.registerDomEvent(document, 'mousedown', (e) => this.onImageClick(e), { capture: true });
  }

  onunload() { this.notes.forEach(removeToolbar); }

  addCommands() {
    const command = (id, name, run) => this.addCommand({ id, name, editorCallback: (_, view) => run(view) });
    command('table', 'Insert table', (view) => insertTable(this.app, view.editor));
    command('code', 'Insert code block', (view) => setCodeBlock(view.editor, ''));
    command('link', 'Insert or edit link', (view) => editLink(this.app, view.editor));
    command('image', 'Insert image', (view) => this.insertImages(view));
    command('attach', 'Attach files', (view) => this.attachFiles(view));
    command('clean-names', 'Clean up image names in this note', (view) => this.images.cleanNames(view.file));
    this.addCommand({
      id: 'lock',
      name: 'Lock or unlock this note',
      checkCallback: (isChecking) => {
        const view = this.app.workspace.getActiveViewOfType(MarkdownView);
        if (!view?.file) return false;
        if (!isChecking) this.locks.toggle(view);
        return true;
      },
    });
  }

  saveSettings() { return this.saveData(this.settings); }

  // --- Shared by the other parts ---

  /** All notes that are open right now, in any tab or window. */
  get notes() {
    const notes = [];
    this.app.workspace.iterateAllLeaves(({ view }) => { if (view instanceof MarkdownView) notes.push(view); });
    return notes;
  }

  /** The open note that an element on the page belongs to. */
  noteAround(el) { return this.notes.find((view) => view.contentEl.contains(el)); }

  /** Run something when Obsidian has drawn its layout, and again after changes to it. */
  onLayout(run, ...otherEvents) {
    const { workspace } = this.app;
    workspace.onLayoutReady(run);
    ['layout-change', ...otherEvents].forEach((name) => this.registerEvent(workspace.on(name, run)));
  }

  /** Add an item to the right-click menu of the folders that fit. */
  addFolderMenuItem(title, icon, fits, onClick) {
    this.registerEvent(this.app.workspace.on('file-menu', (menu, file) => {
      if (!(file instanceof TFolder) || !fits(file)) return;
      menu.addItem((item) => item.setTitle(title).setIcon(icon).onClick(() => onClick(file)));
    }));
  }

  /** Add a button above the file list, after New note and New folder. */
  addExplorerButton(cssClass, icon, label, onClick, onAdded) {
    this.onLayout(() => this.app.workspace.getLeavesOfType('file-explorer').forEach(({ view }) => {
      const bar = view.containerEl.querySelector('.nav-buttons-container');
      if (!bar || bar.querySelector(`.${cssClass}`)) return;
      const button = createDiv({ cls: `clickable-icon nav-action-button wy-explorer-button ${cssClass}`, attr: { 'aria-label': label } });
      setIcon(button, icon);
      button.onclick = onClick;
      const previous = [...bar.querySelectorAll('.wy-explorer-button')].pop() ?? bar.children[1];
      if (previous) previous.after(button);
      else bar.append(button);
      this.register(() => button.remove());
      onAdded?.();
    }));
  }

  // --- New machine ---

  /** New machine: above the file list, in the command list and in the right-click menu of a folder. */
  addMachineButtons() {
    const { workspace, vault } = this.app;
    const open = (folder) => new MachineDialog(this.app, this.attachments, folder).open();
    const openHere = () => open(workspace.getActiveFile()?.parent ?? vault.getRoot());
    this.addExplorerButton('wy-new-machine', 'server', 'New machine', openHere);
    this.addCommand({ id: 'machine', name: 'New machine', callback: openHere });
    this.addFolderMenuItem('New machine', 'server', (folder) => !this.attachments.contains(folder.path), open);
  }

  // --- Images and files in a note ---

  async insertImages(view) {
    const { file: note } = view;
    const files = await pickFiles({ multiple: true, accept: 'image/*' });
    this.insertLinks(view, note, await this.images.addFiles(files, note));
  }

  /** The paperclip: any kind of file. Images still get their clean names. */
  async attachFiles(view) {
    const { file: note } = view;
    const links = [];
    for (const file of await pickFiles({ multiple: true })) {
      const busy = file.size > BIG_FILE ? new Notice(`Adding ${file.name}…`, 0) : null;
      try {
        const store = isImageType(extname(file.name).slice(1)) ? this.images : this.attachments;
        links.push(await store.addFile(file, note));
      } catch (error) {
        reportError(`Could not add ${file.name}`, error);
      }
      busy?.hide();
    }
    this.insertLinks(view, note, links);
  }

  insertLinks(view, note, links) {
    if (!links.length) return;
    if (view.file !== note || view.getMode() === 'preview') { // changed while a big file was being saved
      new Notice('Saved in your attachments. No link was added, because the note is closed or locked.');
      return;
    }
    const { editor } = view;
    const line = insertBlock(editor, links.join('\n\n'));
    const lineAfter = line + links.length * 2 - 1; // the links have blank lines between them
    editor.setCursor({ line: Math.min(lineAfter, editor.lastLine()), ch: 0 });
    editor.focus();
  }

  /** Clicking an image or its caption opens the image editor instead of showing the raw link. */
  onImageClick(e) {
    const { target } = e;
    if (e.button !== 0 || !(target instanceof HTMLElement)) return;

    // The caption is drawn by the embed itself, just below its picture.
    const embedded = target.matches('.image-embed[alt]') ? target.querySelector('img') : null;
    const onCaption = !!embedded && e.clientY > embedded.getBoundingClientRect().bottom;
    const picture = onCaption ? embedded : target;
    if (!(picture instanceof HTMLImageElement)) return;

    const content = target.closest('.markdown-source-view.is-live-preview .cm-content');
    if (!content || target.closest('.markdown-embed, .cm-table-widget, .cm-callout')) return;

    const view = this.noteAround(content);
    const image = view && this.images.find(view, picture);
    if (!image) return;

    e.preventDefault();
    e.stopPropagation();
    new ImageDialog(this.app, this.images, view, image, { focusCaption: onCaption }).open();
  }
};
