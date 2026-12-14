/**
 * Daily Attendance & Punch Station
 * Real-time Live Clock, 1-Click Punch In, Punch Out & Live Stopwatch
 */

document.addEventListener('DOMContentLoaded', function () {
    const station = document.getElementById('punchWidgetStation');
    if (!station) return;

    // --- DOM Elements ---
    const clockEl = document.getElementById('liveDigitalClock');
    const dateEl = document.getElementById('liveCurrentDate');
    const timerDisplay = document.getElementById('punchLiveTimerDisplay');
    const timerTile = document.getElementById('punchTimerTile');
    const stopwatchIcon = document.getElementById('stopwatchIcon');
    const timerSub = document.getElementById('punchTimerSub');
    const btnPunchIn = document.getElementById('btnPunchIn');
    const btnBreakToggle = document.getElementById('btnBreakToggle');
    const btnPunchOut = document.getElementById('btnPunchOut');
    const webPunchDisabledNotice = document.getElementById('webPunchDisabledNotice');
    const completedBanner = document.getElementById('punchCompletedBanner');
    const statusBadge = document.getElementById('punchStatusBadge');
    const statusText = document.getElementById('punchStatusText');
    const statusIcon = document.getElementById('punchStatusIcon');
    const punchInDisplay = document.getElementById('punchInDisplay');
    const punchOutDisplay = document.getElementById('punchOutDisplay');
    const punchRemarks = document.getElementById('punchRemarks');
    const existingRemarksBadge = document.getElementById('existingRemarksBadge');
    const remarksText = document.getElementById('remarksText');

    // --- State ---
    let isPunchedIn = station.getAttribute('data-punched-in') === 'true';
    let isPunchedOut = station.getAttribute('data-punched-out') === 'true';
    let isOnBreak = station.getAttribute('data-on-break') === 'true';
    let allowWebPunch = station.getAttribute('data-allow-web-punch') !== 'false';
    let checkInTimeRaw = station.getAttribute('data-checkin-raw') || '';
    let checkOutTimeRaw = station.getAttribute('data-checkout-raw') || '';
    let anchorWorkedSeconds = parseInt(station.getAttribute('data-worked-seconds') || '', 10);
    if (Number.isNaN(anchorWorkedSeconds)) {
        anchorWorkedSeconds = null;
    }
    let localAnchorMs = Date.now();
    let timerInterval = null;

    // --- Live Digital Clock ---
    function updateClock() {
        const now = new Date();
        if (clockEl) {
            clockEl.textContent = now.toLocaleTimeString('en-US', {
                hour: '2-digit',
                minute: '2-digit',
                second: '2-digit',
                hour12: true
            });
        }
        if (dateEl) {
            dateEl.textContent = now.toLocaleDateString('en-US', {
                weekday: 'short',
                month: 'short',
                day: 'numeric',
                year: 'numeric'
            });
        }
    }
    updateClock();
    setInterval(updateClock, 1000);

    // --- Helpers ---
    function formatDuration(totalSeconds) {
        if (totalSeconds < 0) totalSeconds = 0;
        const h = Math.floor(totalSeconds / 3600);
        const m = Math.floor((totalSeconds % 3600) / 60);
        const s = Math.floor(totalSeconds % 60);
        const pad = (n) => String(n).padStart(2, '0');
        return `${pad(h)}h ${pad(m)}m ${pad(s)}s`;
    }

    function parseTodayTime(timeStr) {
        if (!timeStr) return null;
        const parts = timeStr.split(':');
        if (parts.length < 2) return null;
        const d = new Date();
        d.setHours(parseInt(parts[0], 10) || 0);
        d.setMinutes(parseInt(parts[1], 10) || 0);
        d.setSeconds(parts.length > 2 ? (parseInt(parts[2], 10) || 0) : 0);
        d.setMilliseconds(0);
        return d;
    }

    function syncBreakButtonUI() {
        if (!btnBreakToggle) return;
        btnBreakToggle.style.display = (isPunchedIn && !isPunchedOut && allowWebPunch) ? 'inline-block' : 'none';
        btnBreakToggle.disabled = false;
        if (isOnBreak) {
            btnBreakToggle.classList.remove('btn-warning', 'text-dark');
            btnBreakToggle.classList.add('btn-success');
            btnBreakToggle.innerHTML = '<i class="fa-solid fa-play me-2"></i> Resume Work (End Break)';
        } else {
            btnBreakToggle.classList.remove('btn-success');
            btnBreakToggle.classList.add('btn-warning', 'text-dark');
            btnBreakToggle.innerHTML = '<i class="fa-solid fa-mug-hot me-2"></i> Take Break';
        }
    }

    function updateStopwatch() {
        if (!timerDisplay) return;

        if (isPunchedOut) {
            if (anchorWorkedSeconds !== null) {
                timerDisplay.textContent = formatDuration(anchorWorkedSeconds);
                return;
            }
            if (checkInTimeRaw && checkOutTimeRaw) {
                const inD = parseTodayTime(checkInTimeRaw);
                const outD = parseTodayTime(checkOutTimeRaw);
                if (inD && outD) {
                    const diff = Math.max(0, Math.floor((outD.getTime() - inD.getTime()) / 1000));
                    timerDisplay.textContent = formatDuration(diff);
                }
            }
            return;
        }

        if (isPunchedIn && !isPunchedOut) {
            if (isOnBreak) {
                if (anchorWorkedSeconds !== null) {
                    timerDisplay.textContent = formatDuration(anchorWorkedSeconds);
                }
                return;
            }

            if (anchorWorkedSeconds !== null) {
                const elapsed = anchorWorkedSeconds + Math.max(0, Math.floor((Date.now() - localAnchorMs) / 1000));
                timerDisplay.textContent = formatDuration(elapsed);
                return;
            }

            if (checkInTimeRaw) {
                const inD = parseTodayTime(checkInTimeRaw);
                if (inD) {
                    const now = new Date();
                    const diff = Math.max(0, Math.floor((now.getTime() - inD.getTime()) / 1000));
                    timerDisplay.textContent = formatDuration(diff);
                }
            }
        } else if (!isPunchedIn) {
            timerDisplay.textContent = "00h 00m 00s";
        }
    }

    function startStopwatch() {
        if (timerInterval) clearInterval(timerInterval);
        updateStopwatch();
        timerInterval = setInterval(updateStopwatch, 1000);
    }

    function stopStopwatch() {
        if (timerInterval) {
            clearInterval(timerInterval);
            timerInterval = null;
        }
        updateStopwatch();
    }

    // Initialize stopwatch based on current state
    syncBreakButtonUI();
    if (isPunchedIn && !isPunchedOut && !isOnBreak) {
        startStopwatch();
    } else if (isPunchedIn && !isPunchedOut && isOnBreak) {
        stopStopwatch();
    } else if (isPunchedOut) {
        updateStopwatch();
    }

    // Auto-sync personal Punch Station with biometric/server attendance every 15s
    const empSelectEl = document.getElementById('selectEmployeeId');
    if (!empSelectEl || empSelectEl.tagName !== 'SELECT') {
        setInterval(async function () {
            try {
                const res = await fetch('/Attendance/TodayPunchStatus', {
                    headers: { 'X-Requested-With': 'XMLHttpRequest' },
                    cache: 'no-store'
                });
                if (!res.ok) return;
                const data = await res.json();
                if (!data || !data.found) return;

                const nextIn = Boolean(data.isPunchedIn);
                const nextOut = Boolean(data.isPunchedOut);
                const nextBreak = Boolean(data.isOnBreak);
                const nextAllowWeb = typeof data.allowWebPunch === 'boolean' ? data.allowWebPunch : allowWebPunch;
                const nextInRaw = data.checkInRaw || '';
                const nextOutRaw = data.checkOutRaw || '';

                if (nextIn !== isPunchedIn ||
                    nextOut !== isPunchedOut ||
                    nextBreak !== isOnBreak ||
                    nextAllowWeb !== allowWebPunch ||
                    nextInRaw !== checkInTimeRaw ||
                    nextOutRaw !== checkOutTimeRaw) {
                    window.syncPunchStationFromData(data);
                    if (existingRemarksBadge && remarksText && data.remarks) {
                        remarksText.textContent = data.remarks;
                        existingRemarksBadge.style.display = 'inline-block';
                    }
                }
            } catch {
                // ignore transient network failures during background sync
            }
        }, 15000);
    }

    // --- Toast Notification Helper ---
    function showNotification(msg, isSuccess) {
        let container = document.querySelector('.toast-notification-wrapper');
        if (!container) {
            container = document.createElement('div');
            container.className = 'toast-notification-wrapper';
            document.body.appendChild(container);
        }

        const alertDiv = document.createElement('div');
        alertDiv.className = 'alert ' + (isSuccess ? 'alert-success' : 'alert-danger') + ' alert-dismissible fade show auto-hide-alert';
        alertDiv.setAttribute('role', 'alert');

        const iconClass = isSuccess ? 'fa-circle-check text-success' : 'fa-triangle-exclamation text-danger';
        alertDiv.innerHTML =
            '<div class="d-flex align-items-center">' +
                '<i class="fa-solid ' + iconClass + ' fs-5 me-2"></i>' +
                '<span>' + msg + '</span>' +
            '</div>' +
            '<button type="button" class="btn-close" data-bs-dismiss="alert" aria-label="Close"></button>';

        container.appendChild(alertDiv);

        setTimeout(function () {
            alertDiv.classList.remove('show');
            alertDiv.style.opacity = '0';
            setTimeout(function () {
                alertDiv.remove();
            }, 400);
        }, 4500);
    }

    function getVerificationToken() {
        const tokenInput = document.querySelector('input[name="__RequestVerificationToken"]');
        return tokenInput ? tokenInput.value : '';
    }

    // --- Expose Global Syncer for Multi-Employee & Form Switching ---
    window.syncPunchStationFromData = function (data) {
        if (!data) return;

        if (data.found) {
            isPunchedIn = Boolean(data.isPunchedIn);
            isPunchedOut = Boolean(data.isPunchedOut);
            isOnBreak = Boolean(data.isOnBreak);
            if (typeof data.allowWebPunch === 'boolean') {
                allowWebPunch = data.allowWebPunch;
            }
            checkInTimeRaw = data.checkInRaw || '';
            checkOutTimeRaw = data.checkOutRaw || '';
            anchorWorkedSeconds = typeof data.workedSeconds === 'number' ? data.workedSeconds : null;
            localAnchorMs = Date.now();

            station.setAttribute('data-punched-in', isPunchedIn ? 'true' : 'false');
            station.setAttribute('data-punched-out', isPunchedOut ? 'true' : 'false');
            station.setAttribute('data-on-break', isOnBreak ? 'true' : 'false');
            station.setAttribute('data-allow-web-punch', allowWebPunch ? 'true' : 'false');
            station.setAttribute('data-checkin-raw', checkInTimeRaw);
            station.setAttribute('data-checkout-raw', checkOutTimeRaw);

            if (punchInDisplay) punchInDisplay.textContent = data.checkInDisplay || '--:--';
            if (punchOutDisplay) punchOutDisplay.textContent = data.checkOutDisplay || '--:--';

            if (btnPunchIn) btnPunchIn.style.display = (isPunchedIn || !allowWebPunch) ? 'none' : 'inline-block';
            syncBreakButtonUI();
            if (btnPunchOut) {
                btnPunchOut.style.display = (isPunchedIn && !isPunchedOut && allowWebPunch) ? 'inline-block' : 'none';
                btnPunchOut.disabled = false;
            }
            if (webPunchDisabledNotice) {
                webPunchDisabledNotice.style.setProperty('display', (!allowWebPunch && !isPunchedOut) ? 'flex' : 'none', 'important');
            }
            if (completedBanner) {
                completedBanner.style.setProperty('display', isPunchedOut ? 'flex' : 'none', 'important');
            }

            if (statusBadge) {
                if (isPunchedOut) {
                    statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-info text-dark';
                } else if (isOnBreak) {
                    statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-warning text-dark';
                } else if (isPunchedIn) {
                    statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-success text-white';
                } else {
                    statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-secondary text-white';
                }
            }
            if (statusText) {
                if (isPunchedOut) statusText.textContent = 'Completed for Today';
                else if (isOnBreak) statusText.textContent = 'On Break';
                else if (isPunchedIn) statusText.textContent = 'Punched In / Working';
                else statusText.textContent = data.status || 'Not Punched In';
            }
            if (statusIcon) {
                if (isPunchedOut) statusIcon.className = 'fa-solid fa-circle-check me-1';
                else if (isOnBreak) statusIcon.className = 'fa-solid fa-pause me-1';
                else if (isPunchedIn) statusIcon.className = 'fa-solid fa-circle-play me-1';
                else statusIcon.className = 'fa-solid fa-circle-dot me-1';
            }

            if (timerTile) {
                if (isPunchedIn && !isPunchedOut && !isOnBreak) timerTile.classList.add('active-glow');
                else timerTile.classList.remove('active-glow');
            }
            if (stopwatchIcon) {
                if (isPunchedIn && !isPunchedOut && !isOnBreak) stopwatchIcon.classList.add('fa-spin');
                else stopwatchIcon.classList.remove('fa-spin');
            }
            if (timerSub) {
                if (isPunchedOut) timerSub.textContent = 'Shift Completed';
                else if (isOnBreak) timerSub.textContent = 'On Break (Paused)';
                else if (isPunchedIn) timerSub.textContent = 'Active Working';
                else timerSub.textContent = 'Not Started';
            }

            if (isPunchedIn && !isPunchedOut && !isOnBreak) {
                startStopwatch();
            } else if (isPunchedIn && !isPunchedOut && isOnBreak) {
                stopStopwatch();
            } else if (isPunchedOut) {
                stopStopwatch();
                if (data.duration && timerDisplay) {
                    timerDisplay.textContent = data.duration;
                }
            } else {
                stopStopwatch();
                if (timerDisplay) timerDisplay.textContent = '00h 00m 00s';
            }
        } else {
            // Record not found - Reset to blank state cleanly
            isPunchedIn = false;
            isPunchedOut = false;
            isOnBreak = false;
            checkInTimeRaw = '';
            checkOutTimeRaw = '';
            anchorWorkedSeconds = null;
            localAnchorMs = Date.now();

            station.setAttribute('data-punched-in', 'false');
            station.setAttribute('data-punched-out', 'false');
            station.setAttribute('data-on-break', 'false');
            station.setAttribute('data-checkin-raw', '');
            station.setAttribute('data-checkout-raw', '');

            if (punchInDisplay) punchInDisplay.textContent = '--:--';
            if (punchOutDisplay) punchOutDisplay.textContent = '--:--';

            if (btnPunchIn) {
                btnPunchIn.style.display = allowWebPunch ? 'inline-block' : 'none';
                btnPunchIn.disabled = false;
            }
            syncBreakButtonUI();
            if (btnPunchOut) btnPunchOut.style.display = 'none';
            if (webPunchDisabledNotice) {
                webPunchDisabledNotice.style.setProperty('display', allowWebPunch ? 'none' : 'flex', 'important');
            }
            if (completedBanner) completedBanner.style.setProperty('display', 'none', 'important');

            if (statusBadge) statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-secondary text-white';
            if (statusText) statusText.textContent = 'Not Punched In';
            if (statusIcon) statusIcon.className = 'fa-solid fa-circle-dot me-1';

            if (timerTile) timerTile.classList.remove('active-glow');
            if (stopwatchIcon) stopwatchIcon.classList.remove('fa-spin');
            if (timerSub) timerSub.textContent = 'Not Started';

            stopStopwatch();
            if (timerDisplay) timerDisplay.textContent = '00h 00m 00s';
        }
    };

    // --- 1-Click Punch In Action ---
    if (btnPunchIn) {
        btnPunchIn.addEventListener('click', async function () {
            const remarksVal = punchRemarks ? punchRemarks.value : '';
            btnPunchIn.disabled = true;
            const originalHtml = btnPunchIn.innerHTML;
            btnPunchIn.innerHTML = '<i class="fa-solid fa-spinner fa-spin fs-4 me-2"></i> Punching In...';

            // Capture exact live client time
            const now = new Date();
            const hh = String(now.getHours()).padStart(2, '0');
            const mm = String(now.getMinutes()).padStart(2, '0');
            const ss = String(now.getSeconds()).padStart(2, '0');
            const clientTime24 = `${hh}:${mm}:${ss}`;
            const clientTime12 = now.toLocaleTimeString('en-US', { hour: '2-digit', minute: '2-digit', hour12: true });

            try {
                const formData = new URLSearchParams();
                formData.append('__RequestVerificationToken', getVerificationToken());
                formData.append('remarks', remarksVal);
                formData.append('clientTime', clientTime24);

                const empSelect = document.getElementById('selectEmployeeId');
                if (empSelect && empSelect.value) {
                    formData.append('employeeId', empSelect.value);
                }

                const response = await fetch('/Attendance/PunchIn', {
                    method: 'POST',
                    headers: {
                        'Content-Type': 'application/x-www-form-urlencoded',
                        'X-Requested-With': 'XMLHttpRequest'
                    },
                    body: formData.toString()
                });

                const data = await response.json();

                if (data.success) {
                    isPunchedIn = true;
                    isPunchedOut = false;
                    isOnBreak = false;
                    anchorWorkedSeconds = 0;
                    localAnchorMs = Date.now();
                    checkInTimeRaw = data.checkInRaw || clientTime24;

                    const liveCheckInFormatted = data.checkIn || clientTime12;
                    if (punchInDisplay) punchInDisplay.textContent = liveCheckInFormatted;
                    
                    // Also sync with form input if present on Mark Attendance page
                    const formCheckIn = document.getElementById('formCheckInInput');
                    if (formCheckIn) {
                        formCheckIn.value = data.checkInTime24 || `${hh}:${mm}`;
                    }
                    const checkInPreview = document.getElementById('checkInPreviewText');
                    if (checkInPreview) {
                        checkInPreview.textContent = liveCheckInFormatted;
                    }

                    btnPunchIn.style.display = 'none';
                    syncBreakButtonUI();
                    if (btnPunchOut) {
                        btnPunchOut.style.display = 'inline-block';
                        btnPunchOut.disabled = false;
                    }

                    if (statusBadge) {
                        statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-success text-white';
                    }
                    if (statusText) statusText.textContent = 'Punched In / Working';
                    if (statusIcon) statusIcon.className = 'fa-solid fa-circle-play me-1';

                    if (timerTile) timerTile.classList.add('active-glow');
                    if (stopwatchIcon) stopwatchIcon.classList.add('fa-spin');
                    if (timerSub) timerSub.textContent = 'Active Working';

                    if (existingRemarksBadge && remarksText && remarksVal) {
                        remarksText.textContent = remarksVal;
                        existingRemarksBadge.style.display = 'inline-block';
                    }

                    startStopwatch();
                    showNotification(data.message || 'Punched in successfully!', true);
                } else {
                    btnPunchIn.disabled = false;
                    btnPunchIn.innerHTML = originalHtml;
                    showNotification(data.message || 'Could not punch in.', false);
                }
            } catch (err) {
                console.error('Punch in error:', err);
                btnPunchIn.disabled = false;
                btnPunchIn.innerHTML = originalHtml;
                showNotification('Network error occurred while punching in.', false);
            }
        });
    }

    // --- Take Break / Resume Work Action (Pauses/Resumes timer without Punch Out) ---
    if (btnBreakToggle) {
        btnBreakToggle.addEventListener('click', async function () {
            btnBreakToggle.disabled = true;
            const previousHtml = btnBreakToggle.innerHTML;
            btnBreakToggle.innerHTML = '<i class="fa-solid fa-spinner fa-spin me-2"></i> Updating...';

            try {
                const formData = new URLSearchParams();
                formData.append('__RequestVerificationToken', getVerificationToken());

                const empSelect = document.getElementById('selectEmployeeId');
                if (empSelect && empSelect.value) {
                    formData.append('employeeId', empSelect.value);
                }

                const response = await fetch('/Attendance/ToggleBreak', {
                    method: 'POST',
                    headers: {
                        'Content-Type': 'application/x-www-form-urlencoded',
                        'X-Requested-With': 'XMLHttpRequest'
                    },
                    body: formData.toString()
                });

                const data = await response.json();

                if (data.success) {
                    isOnBreak = Boolean(data.isOnBreak);
                    anchorWorkedSeconds = typeof data.workedSeconds === 'number' ? data.workedSeconds : anchorWorkedSeconds;
                    localAnchorMs = Date.now();

                    station.setAttribute('data-on-break', isOnBreak ? 'true' : 'false');
                    syncBreakButtonUI();

                    if (isOnBreak) {
                        if (statusBadge) statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-warning text-dark';
                        if (statusText) statusText.textContent = 'On Break';
                        if (statusIcon) statusIcon.className = 'fa-solid fa-pause me-1';
                        if (timerTile) timerTile.classList.remove('active-glow');
                        if (stopwatchIcon) stopwatchIcon.classList.remove('fa-spin');
                        if (timerSub) timerSub.textContent = 'On Break (Paused)';
                        stopStopwatch();
                    } else {
                        if (statusBadge) statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-success text-white';
                        if (statusText) statusText.textContent = 'Punched In / Working';
                        if (statusIcon) statusIcon.className = 'fa-solid fa-circle-play me-1';
                        if (timerTile) timerTile.classList.add('active-glow');
                        if (stopwatchIcon) stopwatchIcon.classList.add('fa-spin');
                        if (timerSub) timerSub.textContent = 'Active Working';
                        startStopwatch();
                    }

                    showNotification(data.message || (isOnBreak ? 'Break started.' : 'Work resumed.'), true);
                } else {
                    btnBreakToggle.disabled = false;
                    btnBreakToggle.innerHTML = previousHtml;
                    showNotification(data.message || 'Could not update break status.', false);
                }
            } catch (err) {
                console.error('Break toggle error:', err);
                btnBreakToggle.disabled = false;
                btnBreakToggle.innerHTML = previousHtml;
                showNotification('Network error occurred while updating break.', false);
            }
        });
    }

    // --- 1-Click Punch Out Action ---
    if (btnPunchOut) {
        btnPunchOut.addEventListener('click', async function () {
            if (!confirm('Are you sure you want to Punch Out and finish your shift for today?')) {
                return;
            }

            const remarksVal = punchRemarks ? punchRemarks.value : '';
            btnPunchOut.disabled = true;
            const originalHtml = btnPunchOut.innerHTML;
            btnPunchOut.innerHTML = '<i class="fa-solid fa-spinner fa-spin fs-4 me-2"></i> Punching Out...';

            // Capture exact live client time
            const now = new Date();
            const hh = String(now.getHours()).padStart(2, '0');
            const mm = String(now.getMinutes()).padStart(2, '0');
            const ss = String(now.getSeconds()).padStart(2, '0');
            const clientTime24 = `${hh}:${mm}:${ss}`;
            const clientTime12 = now.toLocaleTimeString('en-US', { hour: '2-digit', minute: '2-digit', hour12: true });

            try {
                const formData = new URLSearchParams();
                formData.append('__RequestVerificationToken', getVerificationToken());
                formData.append('remarks', remarksVal);
                formData.append('clientTime', clientTime24);

                const empSelect = document.getElementById('selectEmployeeId');
                if (empSelect && empSelect.value) {
                    formData.append('employeeId', empSelect.value);
                }

                const response = await fetch('/Attendance/PunchOut', {
                    method: 'POST',
                    headers: {
                        'Content-Type': 'application/x-www-form-urlencoded',
                        'X-Requested-With': 'XMLHttpRequest'
                    },
                    body: formData.toString()
                });

                const data = await response.json();

                if (data.success) {
                    isPunchedOut = true;
                    isOnBreak = false;
                    anchorWorkedSeconds = typeof data.workedSeconds === 'number' ? data.workedSeconds : anchorWorkedSeconds;
                    checkOutTimeRaw = data.checkOutRaw || clientTime24;

                    const liveCheckOutFormatted = data.checkOut || clientTime12;
                    if (punchOutDisplay) punchOutDisplay.textContent = liveCheckOutFormatted;

                    // Also sync with form input if present on Mark Attendance page
                    const formCheckOut = document.getElementById('formCheckOutInput');
                    if (formCheckOut) {
                        formCheckOut.value = data.checkOutTime24 || `${hh}:${mm}`;
                    }
                    const checkOutPreview = document.getElementById('checkOutPreviewText');
                    if (checkOutPreview) {
                        checkOutPreview.textContent = liveCheckOutFormatted;
                    }

                    if (btnBreakToggle) btnBreakToggle.style.display = 'none';
                    btnPunchOut.style.display = 'none';
                    if (completedBanner) completedBanner.style.setProperty('display', 'flex', 'important');

                    if (statusBadge) {
                        statusBadge.className = 'badge rounded-pill px-3 py-2 fs-7 bg-info text-dark';
                    }
                    if (statusText) statusText.textContent = 'Completed for Today';
                    if (statusIcon) statusIcon.className = 'fa-solid fa-circle-check me-1';

                    if (timerTile) timerTile.classList.remove('active-glow');
                    if (stopwatchIcon) stopwatchIcon.classList.remove('fa-spin');
                    if (timerSub) timerSub.textContent = 'Shift Completed';

                    stopStopwatch();
                    if (data.duration && timerDisplay) {
                        timerDisplay.textContent = data.duration;
                    }
                    showNotification(data.message || 'Punched out successfully!', true);
                } else {
                    btnPunchOut.disabled = false;
                    btnPunchOut.innerHTML = originalHtml;
                    showNotification(data.message || 'Could not punch out.', false);
                }
            } catch (err) {
                console.error('Punch out error:', err);
                btnPunchOut.disabled = false;
                btnPunchOut.innerHTML = originalHtml;
                showNotification('Network error occurred while punching out.', false);
            }
        });
    }
});
