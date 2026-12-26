(function () {
    'use strict';

    const root = document.getElementById('chatThread');
    if (!root) {
        return;
    }

    const form = document.getElementById('chatComposerForm');
    const bodyInput = document.getElementById('chatBody');
    const fileInput = document.getElementById('chatFiles');
    const sendBtn = document.getElementById('chatSendBtn');
    const messagesEl = document.getElementById('chatMessages');
    const emptyEl = document.getElementById('chatEmptyState');
    const errorEl = document.getElementById('chatComposerError');
    const fileSummary = document.getElementById('chatFileSummary');
    const charCount = document.getElementById('chatCharCount');
    const pollStatus = document.getElementById('chatPollStatus');
    const refreshBtn = document.getElementById('chatRefreshBtn');

    if (!form || !bodyInput || !fileInput || !sendBtn || !messagesEl) {
        return;
    }

    const config = {
        conversationId: root.dataset.conversationId || '',
        sendUrl: root.dataset.sendUrl || '/Chat/Send',
        messagesUrl: root.dataset.messagesUrl || '/Chat/Messages',
        maxLength: parseInt(root.dataset.maxLength || '2000', 10) || 2000,
        maxFiles: parseInt(root.dataset.maxFiles || '5', 10) || 5,
        maxFileSize: parseInt(root.dataset.maxFileSize || '10485760', 10) || 10485760,
        allowedExt: (root.dataset.allowedExt || '.jpg,.jpeg,.png,.webp,.pdf')
            .split(',')
            .map(function (ext) { return ext.trim().toLowerCase(); })
            .filter(Boolean)
    };

    const maxFileSizeMb = Math.max(1, Math.round(config.maxFileSize / (1024 * 1024)));
    const seenIds = new Set();
    let lastMessageId = '';
    let sending = false;
    let polling = false;
    let pollFailures = 0;
    let pollTimer = null;

    messagesEl.querySelectorAll('[data-message-id]').forEach(function (node) {
        const id = node.getAttribute('data-message-id');
        if (id) {
            seenIds.add(id);
            if (id > lastMessageId) {
                lastMessageId = id;
            }
        }
    });

    function scrollToBottom(force) {
        const distanceFromBottom = messagesEl.scrollHeight - messagesEl.scrollTop - messagesEl.clientHeight;
        if (force || distanceFromBottom < 140) {
            requestAnimationFrame(function () {
                messagesEl.scrollTop = messagesEl.scrollHeight;
            });
        }
    }

    if (messagesEl.querySelector('[data-message-id]')) {
        scrollToBottom(true);
    }

    function setPollStatus(message, isError) {
        if (!pollStatus) {
            return;
        }
        pollStatus.textContent = message;
        pollStatus.classList.toggle('chat-live-status-error', Boolean(isError));
    }

    function showError(message) {
        if (!errorEl) {
            return;
        }
        errorEl.textContent = message || 'Something went wrong. Please try again.';
        errorEl.hidden = false;
    }

    function clearError() {
        if (!errorEl) {
            return;
        }
        errorEl.hidden = true;
        errorEl.textContent = '';
    }

    function makeEl(tag, className, text) {
        const node = document.createElement(tag);
        if (className) {
            node.className = className;
        }
        if (text !== undefined && text !== null) {
            node.textContent = text;
        }
        return node;
    }

    function createMessageNode(message) {
        const article = makeEl('article', message.isOwnMessage ? 'chat-msg chat-msg-own' : 'chat-msg');
        article.setAttribute('data-message-id', message.id || '');
        article.setAttribute('data-sender-id', message.senderUserId || '');

        const meta = makeEl('div', 'chat-msg-meta');
        meta.appendChild(makeEl('span', 'chat-msg-sender', message.isOwnMessage ? 'You' : (message.senderName || 'Participant')));
        meta.appendChild(makeEl('span', 'chat-msg-role', message.senderRoleLabel || 'Participant'));

        const time = makeEl('time', null, message.createdAtDisplay || '');
        if (message.createdAtUtc) {
            time.setAttribute('datetime', message.createdAtUtc);
        }
        meta.appendChild(time);
        article.appendChild(meta);

        if (message.body && String(message.body).trim().length > 0) {
            article.appendChild(makeEl('div', 'chat-msg-body', message.body));
        }

        if (Array.isArray(message.attachments) && message.attachments.length > 0) {
            const wrap = makeEl('div', 'chat-attachments');
            message.attachments.forEach(function (attachment) {
                const link = makeEl('a', 'chat-attachment');
                link.href = attachment.downloadUrl || '#';
                link.setAttribute('download', '');

                const isPdf = String(attachment.contentType || '').toLowerCase() === 'application/pdf';
                link.appendChild(makeEl('span', isPdf ? 'chat-attachment-icon chat-attachment-icon-pdf' : 'chat-attachment-icon', isPdf ? 'PDF' : 'IMG'));

                const info = makeEl('span', 'chat-attachment-info');
                info.appendChild(makeEl('span', 'chat-attachment-name', attachment.originalFileName || 'Evidence file'));
                info.appendChild(makeEl('span', 'chat-attachment-size', 'Evidence file \u00B7 ' + (attachment.formattedFileSize || '')));
                link.appendChild(info);

                wrap.appendChild(link);
            });
            article.appendChild(wrap);
        }

        return article;
    }

    function appendMessages(messages) {
        if (!Array.isArray(messages) || messages.length === 0) {
            return false;
        }

        let added = false;
        const shouldStick = messagesEl.scrollHeight - messagesEl.scrollTop - messagesEl.clientHeight < 140;

        messages.forEach(function (message) {
            if (!message || !message.id || seenIds.has(message.id)) {
                return;
            }

            seenIds.add(message.id);
            if (message.id > lastMessageId) {
                lastMessageId = message.id;
            }

            if (emptyEl) {
                emptyEl.hidden = true;
            }
            messagesEl.appendChild(createMessageNode(message));
            added = true;
        });

        if (added) {
            scrollToBottom(shouldStick);
        }
        return added;
    }

    function formatBytes(bytes) {
        if (bytes < 1024) {
            return bytes + ' B';
        }
        if (bytes < 1024 * 1024) {
            return (bytes / 1024).toFixed(1) + ' KB';
        }
        return (bytes / (1024 * 1024)).toFixed(2) + ' MB';
    }

    function updateCharCount() {
        if (charCount) {
            charCount.textContent = bodyInput.value.length + ' / ' + config.maxLength;
        }
    }

    function updateFileSummary() {
        if (!fileSummary) {
            return;
        }
        const files = Array.from(fileInput.files || []);
        if (files.length === 0) {
            fileSummary.textContent = 'No files selected';
            fileSummary.classList.remove('chat-file-summary-active');
            return;
        }
        const total = files.reduce(function (sum, file) { return sum + file.size; }, 0);
        fileSummary.textContent = files.length + ' file' + (files.length === 1 ? '' : 's') + ' \u00B7 ' + formatBytes(total);
        fileSummary.classList.add('chat-file-summary-active');
    }

    function getSelectedFiles() {
        return Array.from(fileInput.files || []);
    }

    function validateFiles(files) {
        if (files.length === 0) {
            return null;
        }
        if (files.length > config.maxFiles) {
            return 'You can attach at most ' + config.maxFiles + ' evidence files per message.';
        }

        for (const file of files) {
            if (!file.name) {
                return 'One of the selected files has an invalid name.';
            }
            const dot = file.name.lastIndexOf('.');
            const ext = dot >= 0 ? file.name.slice(dot).toLowerCase() : '';
            if (!ext || config.allowedExt.indexOf(ext) === -1) {
                return "File '" + file.name + "' is not allowed. Permitted types: " + config.allowedExt.join(', ') + '.';
            }
            if (file.size <= 0) {
                return "File '" + file.name + "' is empty and cannot be uploaded.";
            }
            if (file.size > config.maxFileSize) {
                return "File '" + file.name + "' exceeds the maximum allowed size of " + maxFileSizeMb + ' MB.';
            }
        }
        return null;
    }

    function setSendingState(isSending) {
        sendBtn.disabled = isSending;
        sendBtn.textContent = isSending ? 'Sending...' : 'Send Message';
        form.classList.toggle('chat-composer-busy', isSending);
    }

    function schedulePoll(delayMs) {
        clearTimeout(pollTimer);
        const delay = typeof delayMs === 'number'
            ? delayMs
            : (pollFailures > 0 ? Math.min(15000, 3000 * pollFailures) : 3000);
        pollTimer = setTimeout(poll, delay);
    }

    async function poll() {
        if (polling || document.hidden) {
            schedulePoll();
            return;
        }

        polling = true;
        try {
            const url = new URL(config.messagesUrl, window.location.origin);
            url.searchParams.set('conversationId', config.conversationId);
            if (lastMessageId) {
                url.searchParams.set('after', lastMessageId);
            }

            const response = await fetch(url.toString(), {
                method: 'GET',
                credentials: 'same-origin',
                cache: 'no-store',
                headers: {
                    'Accept': 'application/json',
                    'X-Requested-With': 'XMLHttpRequest'
                }
            });

            if (response.redirected) {
                setPollStatus('Session expired. Redirecting to sign in...', true);
                window.location.href = response.url;
                return;
            }

            if (!response.ok) {
                throw new Error('HTTP ' + response.status);
            }

            const data = await response.json();
            if (!data || !data.success) {
                throw new Error((data && data.error) || 'Could not refresh messages.');
            }

            const hadFailures = pollFailures > 0;
            pollFailures = 0;
            const added = appendMessages(data.messages);
            if (added || hadFailures) {
                const now = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
                setPollStatus('Live \u00B7 checked at ' + now, false);
            }
        } catch (error) {
            pollFailures += 1;
            setPollStatus(
                pollFailures >= 2
                    ? 'Connection interrupted. Retrying automatically...'
                    : 'Live update check failed. Retrying...',
                true);
        } finally {
            polling = false;
            schedulePoll();
        }
    }

    bodyInput.addEventListener('input', updateCharCount);
    fileInput.addEventListener('change', function () {
        updateFileSummary();
        clearError();
    });

    if (refreshBtn) {
        refreshBtn.addEventListener('click', function () {
            clearTimeout(pollTimer);
            poll();
        });
    }

    messagesEl.addEventListener('scroll', function () {
        // Reserved for future read receipts; scrolling remains local to the message pane.
    }, { passive: true });

    form.addEventListener('submit', async function (event) {
        event.preventDefault();
        if (sending) {
            return;
        }

        clearError();
        const body = bodyInput.value.trim();
        const files = getSelectedFiles();

        if (body.length === 0 && files.length === 0) {
            showError('Write a message or attach at least one evidence file.');
            bodyInput.focus();
            return;
        }
        if (body.length > config.maxLength) {
            showError('A message can contain at most ' + config.maxLength + ' characters.');
            return;
        }
        const fileError = validateFiles(files);
        if (fileError) {
            showError(fileError);
            return;
        }

        sending = true;
        setSendingState(true);

        try {
            const response = await fetch(config.sendUrl, {
                method: 'POST',
                body: new FormData(form),
                credentials: 'same-origin',
                headers: {
                    'Accept': 'application/json',
                    'X-Requested-With': 'XMLHttpRequest'
                }
            });

            if (response.redirected) {
                window.location.href = response.url;
                return;
            }

            let data = null;
            try {
                data = await response.json();
            } catch (parseError) {
                data = null;
            }

            if (!response.ok || !data || !data.success) {
                if (response.status === 403) {
                    showError((data && data.error) || 'You are not authorized to send a message in this conversation.');
                } else if (response.status === 404) {
                    showError((data && data.error) || 'This conversation no longer exists.');
                } else {
                    showError((data && data.error) || ('Message could not be sent (HTTP ' + response.status + ').'));
                }
                return;
            }

            if (data.message) {
                appendMessages([data.message]);
            }

            form.reset();
            updateCharCount();
            updateFileSummary();
            setPollStatus('Message sent. Live updates are active.', false);
            clearTimeout(pollTimer);
            schedulePoll(1200);
            bodyInput.focus();
        } catch (error) {
            showError('Network error: could not reach GlassDesk. Check your connection and try again.');
            setPollStatus('Offline or connection lost. New messages will load when the network returns.', true);
        } finally {
            sending = false;
            setSendingState(false);
        }
    });

    window.addEventListener('online', function () {
        setPollStatus('Network restored. Checking for new messages...', false);
        clearTimeout(pollTimer);
        poll();
    });

    window.addEventListener('offline', function () {
        setPollStatus('You are offline. New messages will load when the connection returns.', true);
    });

    document.addEventListener('visibilitychange', function () {
        if (!document.hidden) {
            clearTimeout(pollTimer);
            poll();
        }
    });

    updateCharCount();
    updateFileSummary();
    schedulePoll();
})();
