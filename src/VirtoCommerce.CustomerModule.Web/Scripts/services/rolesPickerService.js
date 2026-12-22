angular.module('virtoCommerce.customerModule')
    .factory('virtoCommerce.customerModule.rolesPickerService', ['platformWebApp.roles', 'platformWebApp.settings', 'platformWebApp.settingsV2',
        function (roles, settings, settingsV2) {
            return {
                create: function (options) {
                    var whitelist = [];

                    if (options.whitelistSettingId) {
                        var globalWhitelist = settings.getValues({ id: options.whitelistSettingId }) || [];
                        whitelist = globalWhitelist;
                        globalWhitelist.$promise.then(reapplyWhitelist);

                        if (options.storeId) {
                            settingsV2.getTenantValues({ tenantType: 'Store', tenantId: options.storeId }).$promise.then(function (values) {
                                var storeValues = (values && values[options.whitelistSettingId]) || [];
                                if (storeValues.length) {
                                    whitelist = storeValues;
                                    reapplyWhitelist();
                                }
                            });
                        }
                    }

                    var pageSize = 20;
                    // With a whitelist the role search is read in large pages, so one request usually covers all roles
                    var whitelistPageSize = 1000;
                    var requestToken = 0;
                    var lastKeyword = null;
                    var lastFetchedRoles = [];

                    function isRoleAvailable(role) {
                        var selected = (options.getSelectedRoles() || []).map(function (r) {
                            return r.roleId || r.id;
                        });

                        return selected.indexOf(role.id) === -1;
                    }

                    // Keeps the exposed list exactly in sync with the current selection - ui-select resolves
                    // clicks by index into this array, so it must never be filtered again after being rendered.
                    function updateAvailableRoles() {
                        options.onAvailableRolesChanged(lastFetchedRoles.filter(isRoleAvailable));
                    }

                    function filterByWhitelist(allRoles) {
                        if (!whitelist.length) {
                            return allRoles;
                        }

                        var whitelistLower = whitelist.map(function (value) {
                            return value.toLowerCase();
                        });

                        return allRoles.filter(function (r) {
                            return whitelistLower.indexOf(r.name.toLowerCase()) !== -1 ||
                                whitelistLower.indexOf((r.id || '').toLowerCase()) !== -1;
                        });
                    }

                    function reapplyWhitelist() {
                        // A whitelist that arrives after the first search needs all pages, not the first one
                        if (lastKeyword !== null) {
                            refresh(lastKeyword);
                        }
                    }

                    // With a whitelist, the allowed roles can be on any page of the role search, so all pages are loaded
                    function loadRoles(keyword, token, skip, loaded) {
                        var take = whitelist.length ? whitelistPageSize : pageSize;

                        roles.search({ keyword: keyword, skip: skip, take: take }).$promise.then(function (data) {
                            if (token !== requestToken) {
                                return;
                            }

                            var page = data.results || [];
                            loaded = loaded.concat(page);

                            // Rely on totalCount when present, so a server that caps take below the page size does not cut the list
                            var hasMore = typeof data.totalCount === 'number' ? page.length > 0 && loaded.length < data.totalCount : page.length === take;

                            if (whitelist.length && hasMore) {
                                loadRoles(keyword, token, skip + page.length, loaded);
                                return;
                            }

                            lastFetchedRoles = filterByWhitelist(loaded);
                            updateAvailableRoles();
                        });
                    }

                    function refresh(keyword) {
                        requestToken++;
                        lastKeyword = keyword || '';
                        loadRoles(lastKeyword, requestToken, 0, []);
                    }

                    return {
                        refresh: refresh,

                        syncAvailableRoles: updateAvailableRoles,

                        normalizeSelected: function (selectedRoles) {
                            for (var i = 0; i < selectedRoles.length; i++) {
                                var r = selectedRoles[i];

                                if (!r.roleId && r.id) {
                                    selectedRoles[i] = { roleId: r.id, roleName: r.name };
                                }
                            }
                        }
                    };
                }
            };
        }
    ]);
