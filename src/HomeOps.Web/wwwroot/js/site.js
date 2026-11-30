document.querySelectorAll('[data-reveal]').forEach(button => {
    button.addEventListener('click', () => {
        const shown = button.getAttribute('aria-pressed') !== 'true';
        button.closest('form').querySelectorAll('input[data-secret]').forEach(input => {
            input.type = shown ? 'text' : 'password';
        });
        button.setAttribute('aria-pressed', String(shown));
        button.textContent = shown ? 'Masquer' : 'Afficher';
    });
});
