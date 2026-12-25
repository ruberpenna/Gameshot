// 관리자 상품 등록·수정 화면: 대표 이미지 미리 보기, 상세 이미지 추가·삭제·순서, 저장하지 않은 내용 지키기
(() => {
    const form = document.getElementById('productForm');
    const list = document.getElementById('detailImages');
    const limit = {
        count: Number(list.dataset.maxCount),
        bytes: Number(list.dataset.maxBytes),
        batch: Number(list.dataset.maxBatchBytes),
    };
    const mb = bytes => `${Math.round(bytes / 1024 / 1024)}MB`;

    // 올릴 수 없는 파일이면 그 이유 (마지막 확인은 서버가 한다)
    function problemOf(file) {
        if (!/\.(jpe?g|png|webp)$/i.test(file.name)) return 'jpg·png·webp 파일만 올릴 수 있습니다.';
        if (file.size > limit.bytes) return `${mb(limit.bytes)}보다 큰 파일은 올릴 수 없습니다.`;
        return null;
    }
    const cannotOpen = '이미지로 열 수 없는 파일입니다.'; // 확장자만 바꾼 파일 등은 미리 보기가 실패할 때 알 수 있다
    const tooMany = `상세 이미지는 ${limit.count}장까지 넣을 수 있습니다.`;

    // ---- 대표 이미지: 고른 그림과 케이스 틀을 저장 전에 미리 보기 ----

    const thumbnail = document.getElementById('thumbnail');
    const thumbProblem = document.getElementById('thumbProblem');
    const plain = document.getElementById('thumbPreview');
    const framed = document.getElementById('thumbCase');
    const frame = document.getElementById('Form_ShowCaseFrame');
    const saved = { src: plain.getAttribute('src'), frame: frame.checked };

    function showThumb() {
        const hasImage = !!plain.getAttribute('src');
        plain.classList.toggle('d-none', !hasImage || frame.checked);
        framed.classList.toggle('d-none', !hasImage || !frame.checked);
        document.getElementById('thumbEmpty').classList.toggle('d-none', hasImage);
    }

    // 쓸 수 없는 파일이면 이유를 알리고 원래 이미지로 되돌린다
    function pickThumb(problem) {
        thumbProblem.textContent = problem ? `${thumbnail.files[0].name}: ${problem}` : '';
        if (problem) thumbnail.value = '';

        const picked = thumbnail.files[0];
        const src = picked ? URL.createObjectURL(picked) : saved.src;
        plain.setAttribute('src', src);
        framed.querySelector('img').setAttribute('src', src);
        frame.checked = picked ? false : saved.frame; // 직접 올리는 것은 패키지 사진일 때가 많다. 표지 그림이면 다시 켠다
        showThumb();
    }

    thumbnail.addEventListener('change', () => pickThumb(thumbnail.files[0] ? problemOf(thumbnail.files[0]) : null));
    plain.addEventListener('error', () => { if (thumbnail.files[0]) pickThumb(cannotOpen); });
    frame.addEventListener('change', showThumb);

    // ---- 상세 이미지: 화면에서 바꾼 것을 '저장' 한 번에 보낸다 ----

    const picker = document.getElementById('detailFiles');
    const template = document.getElementById('detailTile');
    const problems = document.getElementById('detailProblems');
    const newFiles = new Map(); // 새 이미지 칸 → 올릴 파일

    const isRemoved = tile => !!tile.querySelector('[name="Images.Removed"]')?.checked;
    const shownTiles = () => [...list.children].filter(tile => !isRemoved(tile));

    // 보이는 순서에 맞춰 보낼 파일, 새 이미지 순번("new-0"), 번호 목록, 장수를 맞춘다
    function sync() {
        const shown = shownTiles();
        const files = new DataTransfer();
        for (const tile of list.children) {
            if (newFiles.has(tile)) {
                tile.querySelector('[name="Images.Order"]').value = `new-${files.items.length}`;
                files.items.add(newFiles.get(tile));
            }
            const position = tile.querySelector('[data-position]');
            position.replaceChildren(...shown.map((_, i) => new Option(`${i + 1}번째`, i + 1)));
            position.value = shown.indexOf(tile) + 1; // 삭제할 이미지는 번호가 없어 빈칸
            position.disabled = isRemoved(tile);
        }
        picker.files = files.files;
        // 삭제를 되돌려서 넘친 경우. 올리고 나서 거절되지 않게 브라우저가 저장을 막는다
        picker.setCustomValidity(newFiles.size > 0 && shown.length > limit.count ? tooMany : '');
        document.getElementById('detailCount').textContent = shown.length;
    }

    function moveTo(tile, position) {
        const others = shownTiles().filter(t => t !== tile);
        if (position <= others.length) others[position - 1].before(tile);
        else others.at(-1)?.after(tile);
    }

    function reject(file, problem) {
        problems.append(Object.assign(document.createElement('div'), { textContent: `${file.name}: ${problem}` }));
    }

    // 아직 저장하지 않은 새 이미지는 바로 뺀다
    function discard(tile) {
        URL.revokeObjectURL(tile.querySelector('img').src);
        newFiles.delete(tile);
        tile.remove();
        sync();
    }

    picker.addEventListener('change', () => {
        problems.replaceChildren();
        let room = limit.count - shownTiles().length;
        let batch = [...newFiles.values()].reduce((sum, file) => sum + file.size, 0);
        for (const file of picker.files) {
            const problem = problemOf(file)
                ?? (room <= 0 ? tooMany : null)
                ?? (batch + file.size > limit.batch ? `한 번에 ${mb(limit.batch)}까지 올릴 수 있습니다. 저장한 뒤 이어서 올려 주세요.` : null);
            if (problem) {
                reject(file, problem);
                continue;
            }
            const tile = template.content.firstElementChild.cloneNode(true);
            const photo = tile.querySelector('img');
            photo.addEventListener('error', () => {
                if (!newFiles.has(tile)) return;
                discard(tile);
                reject(file, cannotOpen);
            });
            photo.src = URL.createObjectURL(file);
            newFiles.set(tile, file);
            list.append(tile);
            room--;
            batch += file.size;
        }
        sync();
    });

    list.addEventListener('change', e => {
        const tile = e.target.closest('li');
        if (!e.target.matches('[data-position]')) {
            sync(); // 삭제 표시를 켜거나 끔
            return;
        }
        moveTo(tile, Number(e.target.value));
        sync();
        // 옮긴 이미지를 눈으로 따라갈 수 있게
        e.target.focus({ preventScroll: true });
        tile.scrollIntoView({ block: 'nearest' });
        tile.animate({ boxShadow: ['0 0 0 4px var(--gs-accent)', '0 0 0 4px transparent'] }, 1200);
    });

    list.addEventListener('click', e => {
        if (e.target.closest('[data-discard]')) discard(e.target.closest('li'));
    });

    sync();

    // ---- 저장하지 않은 내용이 있으면, 다른 줄의 저장을 누르거나 화면을 떠날 때 한 번 묻는다 ----

    const unsaved = new Set(form.dataset.unsaved ? [form] : []);
    let sent = null;

    function setBusy(target, busy) {
        for (const button of [...target.elements].filter(x => x.type === 'submit')) {
            button.dataset.label ??= button.textContent;
            button.textContent = busy ? '저장 중…' : button.dataset.label;
            button.disabled = busy; // 큰 파일을 올리는 동안 두 번 누르지 않게
        }
    }

    for (const type of ['input', 'change']) {
        document.addEventListener(type, e => { if (e.target.form) unsaved.add(e.target.form); });
    }
    document.addEventListener('submit', e => {
        sent = e.target;
        unsaved.delete(sent);
        setBusy(sent, true);
    });
    window.addEventListener('beforeunload', e => {
        if (unsaved.size === 0) return;
        e.preventDefault();
        // 묻는 창에서 남기로 했으면 이어서 고치고 저장할 수 있게 되돌린다
        setTimeout(() => {
            if (!sent) return;
            unsaved.add(sent);
            setBusy(sent, false);
            sent = null;
        });
    });
    window.addEventListener('pageshow', e => { if (e.persisted && sent) setBusy(sent, false); });
})();
