(() => {
    const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
    const nav = document.querySelector('.app-navbar'), top = document.getElementById('toTop');
    const onScroll = () => {
        if (nav) nav.classList.toggle('scrolled', scrollY > 10);
        if (top) top.classList.toggle('is-visible', scrollY > 400);
    };
    addEventListener('scroll', onScroll, { passive: true });
    onScroll();
    if (top) top.onclick = () => scrollTo({ top: 0, behavior: calm ? 'auto' : 'smooth' });
    document.querySelectorAll('.nav-link').forEach(a => {
        const href = a.getAttribute('href') || '';
        a.classList.toggle('active', a.pathname === location.pathname && !href.startsWith('#'));
    });
    const search = document.getElementById('serviceSearch');
    if (search) {
        search.oninput = () => document.querySelectorAll('.service').forEach(c => {
            c.hidden = !c.textContent.toLowerCase().includes(search.value.toLowerCase());
        });
    }
    if (calm || !('IntersectionObserver' in window)) return;
    const io = new IntersectionObserver(list => list.forEach(e => {
        if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); }
    }), { threshold: 0.12 });
    document.querySelectorAll('.reveal, .app-container > .card').forEach(el => {
        el.classList.add('reveal', 'wait');
        io.observe(el);
    });
    document.querySelectorAll('[data-tilt]').forEach(el => {
        el.onmousemove = e => {
            const r = el.getBoundingClientRect();
            el.style.transform = `perspective(900px) rotateY(${((e.clientX - r.left) / r.width - 0.5) * 10}deg) rotateX(${(0.5 - (e.clientY - r.top) / r.height) * 8}deg)`;
        };
        el.onmouseleave = () => el.style.transform = '';
    });
})();