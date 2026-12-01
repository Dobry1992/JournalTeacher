// Небольшая замена функциональности AdminLTE App (dist/js/adminlte.js удалён):
// тултипы, коллапс карточек и подсветка текущего пункта меню.
$(function () {
    // Тултипы: часть элементов размечена data-html="true" (несколько строк в title),
    // инициализируем делегированно, как это делал adminlte.js
    $('body').tooltip({ selector: '[data-toggle="tooltip"]:not([data-html="true"])' });
    $('body').tooltip({ selector: '[data-toggle="tooltip"][data-html="true"]', html: true });

    // Текущий пункт навигации (совпадение пути или его префикс)
    var path = window.location.pathname.toLowerCase();
    if (path.length > 1) {
        $('.app-navbar .nav-link[href]').each(function () {
            var href = ($(this).attr('href') || '').toLowerCase();
            if (href && href !== '/' && (href === path || path.indexOf(href) === 0)) {
                $(this).addClass('active-nav');
                $(this).closest('.dropdown').children('.dropdown-toggle').addClass('active-nav');
            }
        });
    }
});

// Кнопки карточек data-card-widget="collapse" (35 мест в представлений)
$(document).on('click', '[data-card-widget="collapse"]', function (e) {
    e.preventDefault();
    var $card = $(this).closest('.card');
    $card.children('.card-body, .card-footer').slideToggle(150);
    $card.toggleClass('collapsed-card');
    $(this).find('i').toggleClass('fa-minus fa-plus');
});

$(document).on('click', '[data-card-widget="remove"]', function (e) {
    e.preventDefault();
    $(this).closest('.card').fadeOut(150, function () { $(this).remove(); });
});
