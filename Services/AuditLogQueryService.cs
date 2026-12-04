using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PunchServerMVC.Services
{
    public static class AuditLogQueryService
    {
        public static IQueryable<AuditLog> ApplyFilters(
            IQueryable<AuditLog> query,
            string? auditAction,
            string? search,
            DateTime? from,
            DateTime? to)
        {
            if (!string.IsNullOrWhiteSpace(auditAction))
            {
                query = query.Where(a => a.Action == auditAction);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(a =>
                    a.ActorName.Contains(term) ||
                    a.TargetName.Contains(term) ||
                    a.Details.Contains(term));
            }

            if (from.HasValue)
            {
                query = query.Where(a => a.TimestampUtc >= from.Value.Date.ToUniversalTime());
            }

            if (to.HasValue)
            {
                query = query.Where(a => a.TimestampUtc < to.Value.Date.AddDays(1).ToUniversalTime());
            }

            return query;
        }

        public static Task<List<AuditLog>> GetFilteredLogsAsync(
            IQueryable<AuditLog> query,
            string? auditAction,
            string? search,
            DateTime? from,
            DateTime? to,
            int take = 500)
        {
            return ApplyFilters(query, auditAction, search, from, to)
                .OrderByDescending(a => a.TimestampUtc)
                .Take(take)
                .ToListAsync();
        }
    }
}
